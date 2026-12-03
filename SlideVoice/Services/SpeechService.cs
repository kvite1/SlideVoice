using SlideVoice.Models;

namespace SlideVoice.Services;

/// <summary>Какой голос сейчас реально звучит.</summary>
public enum VoiceState
{
    Checking,
    Local,            // естественный голос Piper на компьютере
    Online,           // нейросетевой голос Microsoft через интернет
    WindowsFallback,  // запасной голос Windows
    Unavailable,
}

/// <summary>
/// Единая точка синтеза речи. Порядок запасных вариантов:
/// выбранный голос → естественный голос Piper (без интернета) → голос Windows.
/// Короткие фразы кэшируются — подсказки со второго раза звучат мгновенно.
/// </summary>
public sealed class SpeechService
{
    public const string PiperPrefix = "piper:";
    public const string OnlinePrefix = "neural:";
    public const string WindowsPrefix = "windows:";

    private const int CacheLimit = 400;
    private const int CacheableLength = 300;
    private static readonly TimeSpan OfflineRetryDelay = TimeSpan.FromMinutes(5);

    private static readonly Dictionary<string, string> PiperTitles = new()
    {
        ["ru_RU-irina-medium"] = "Ирина — естественный женский, без интернета",
        ["ru_RU-denis-medium"] = "Денис — естественный мужской, без интернета",
        ["ru_RU-dmitri-medium"] = "Дмитрий (Piper) — естественный мужской, без интернета",
        ["ru_RU-ruslan-medium"] = "Руслан — естественный мужской, без интернета",
    };

    private static readonly (string Voice, string Title)[] OnlineVoices =
    {
        ("en-US-AvaMultilingualNeural", "Ава — разговорный женский (нужен интернет)"),
        ("en-US-AndrewMultilingualNeural", "Эндрю — разговорный мужской (нужен интернет)"),
        ("en-US-EmmaMultilingualNeural", "Эмма — тёплый женский (нужен интернет)"),
        ("en-US-BrianMultilingualNeural", "Брайан — спокойный мужской (нужен интернет)"),
        ("ru-RU-SvetlanaNeural", "Светлана — русский женский (нужен интернет)"),
        ("ru-RU-DmitryNeural", "Дмитрий — русский мужской (нужен интернет)"),
    };

    private readonly PiperVoiceEngine _piper = new();
    private readonly NeuralVoiceEngine _online = new();
    private readonly WindowsVoiceEngine _windows = new();
    private readonly SemaphoreSlim _onlineGate = new(3, 3);
    private readonly Dictionary<string, AudioClip> _cache = new();
    private readonly Queue<string> _cacheOrder = new();
    private readonly object _cacheLock = new();
    private DateTime _offlineUntil = DateTime.MinValue;
    private VoiceState _state = VoiceState.Checking;

    /// <summary>Меняется, когда реально звучащий голос переключается.</summary>
    public event EventHandler? StateChanged;

    public VoiceState State
    {
        get => _state;
        private set
        {
            if (_state == value) return;
            _state = value;
            Log.Info($"Состояние голоса: {value}");
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Голос по умолчанию: естественный голос без интернета, если он установлен.</summary>
    public string DefaultVoiceId =>
        _piper.IsAvailable ? PiperPrefix + PreferredPiperVoice() : OnlinePrefix + OnlineVoices[0].Voice;

    public IReadOnlyList<VoiceOption> GetVoices()
    {
        var voices = new List<VoiceOption>();
        foreach (var voice in _piper.InstalledVoices())
            voices.Add(new VoiceOption(PiperPrefix + voice,
                PiperTitles.TryGetValue(voice, out var title) ? title : $"{voice} — без интернета"));
        voices.AddRange(OnlineVoices.Select(v => new VoiceOption(OnlinePrefix + v.Voice, v.Title)));
        voices.AddRange(_windows.InstalledVoices()
            .Select(v => new VoiceOption(WindowsPrefix + v.Name, $"{v.Name} — голос Windows ({v.Culture})")));
        return voices;
    }

    /// <summary>Проверка при запуске: заодно готовит в кэше первую фразу.</summary>
    public async Task WarmUpAsync(NarrationSettings settings)
    {
        try { await SynthesizeAsync("Готово.", settings, CancellationToken.None); }
        catch (Exception ex) { Log.Error("Проверка голоса", ex); }
    }

    /// <summary>Проверяет каждый способ синтеза и возвращает понятный отчёт.</summary>
    public async Task<string> DiagnoseAsync()
    {
        var lines = new List<string>();
        async Task Check(string title, Func<Task<AudioClip>> run)
        {
            try
            {
                var clip = await run();
                lines.Add($"{title}: работает ({clip.Duration.TotalSeconds:0.0} с звука).");
            }
            catch (Exception ex)
            {
                Log.Error($"Проверка: {title}", ex);
                lines.Add($"{title}: не работает — {ex.Message}");
            }
        }

        if (_piper.IsAvailable)
            await Check($"Голоса без интернета (Piper, {_piper.Location})",
                () => _piper.SynthesizeAsync("Проверка.", PreferredPiperVoice(), 0, CancellationToken.None));
        else
            lines.Add("Голоса без интернета (Piper): не встроены в эту сборку программы. " +
                      "Проверьте на GitHub, что шаг «Голоса без интернета (Piper)» завершился зелёной галочкой.");

        await Check("Голоса из интернета (Microsoft)", async () =>
        {
            var mp3 = await _online.SynthesizeAsync("Проверка.", OnlineVoices[0].Voice, 0, 0, CancellationToken.None);
            return AudioClip.FromMp3(mp3);
        });
        await Check("Голос Windows", () => _windows.SynthesizeAsync("Проверка.", null, 0, CancellationToken.None));
        _offlineUntil = DateTime.MinValue;   // после проверки снова пробуем выбранный голос
        var report = string.Join(" ", lines);
        Log.Info("Проверка голосов: " + report);
        return report;
    }

    public async Task<AudioClip> SynthesizeAsync(string text, NarrationSettings settings, CancellationToken ct)
    {
        var voiceId = string.IsNullOrEmpty(settings.VoiceId) ? DefaultVoiceId : settings.VoiceId;
        // Сокращения, символы, английские слова и словарь пользователя → как это произносить
        text = TextNormalizer.Normalize(text, settings.Pronunciations);
        if (string.IsNullOrWhiteSpace(text)) return new AudioClip(Array.Empty<float>());
        var key = $"{voiceId}|{settings.Rate}|{settings.Pitch}|{text}";
        if (text.Length <= CacheableLength && TryGetCached(key) is { } cached) return cached;

        var (clip, asRequested) = await SynthesizeUncachedAsync(text, voiceId, settings, ct);
        // Запасной голос не кэшируем: когда выбранный заработает, фраза прозвучит им
        if (asRequested && text.Length <= CacheableLength) AddToCache(key, clip);
        return clip;
    }

    private async Task<(AudioClip Clip, bool AsRequested)> SynthesizeUncachedAsync(
        string text, string voiceId, NarrationSettings settings, CancellationToken ct)
    {
        if (voiceId.StartsWith(WindowsPrefix, StringComparison.Ordinal))
            return (await WindowsAsync(text, voiceId[WindowsPrefix.Length..], settings.Rate, ct), true);

        if (voiceId.StartsWith(PiperPrefix, StringComparison.Ordinal))
        {
            var local = await TryPiperAsync(text, voiceId[PiperPrefix.Length..], settings.Rate, ct);
            if (local is not null) return (local, true);
        }
        else if (voiceId.StartsWith(OnlinePrefix, StringComparison.Ordinal) && DateTime.UtcNow >= _offlineUntil)
        {
            var online = await TryOnlineAsync(text, voiceId[OnlinePrefix.Length..], settings, ct);
            if (online is not null) return (online, true);
        }

        // Запасные варианты: естественный голос без интернета, затем голос Windows
        if (!voiceId.StartsWith(PiperPrefix, StringComparison.Ordinal) && _piper.IsAvailable)
        {
            var local = await TryPiperAsync(text, PreferredPiperVoice(), settings.Rate, ct);
            if (local is not null) return (local, false);
        }
        var fallback = await WindowsAsync(text, null, settings.Rate, ct);
        State = VoiceState.WindowsFallback;
        return (fallback, false);
    }

    private async Task<AudioClip?> TryPiperAsync(string text, string voice, int rate, CancellationToken ct)
    {
        try
        {
            var clip = await _piper.SynthesizeAsync(text, voice, rate, ct);
            State = VoiceState.Local;
            return clip;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error("Голос Piper", ex);
            return null;
        }
    }

    private async Task<AudioClip?> TryOnlineAsync(string text, string voice, NarrationSettings settings, CancellationToken ct)
    {
        await _onlineGate.WaitAsync(ct);
        try
        {
            var mp3 = await _online.SynthesizeAsync(text, voice, settings.Rate * 5, settings.Pitch * 2, ct);
            var clip = await Task.Run(() => AudioClip.FromMp3(mp3), ct);
            State = VoiceState.Online;
            return clip;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Нет интернета или сервис недоступен в регионе — 5 минут не пытаемся, работаем без него
            Log.Error("Голос из интернета", ex);
            _offlineUntil = DateTime.UtcNow + OfflineRetryDelay;
            return null;
        }
        finally
        {
            _onlineGate.Release();
        }
    }

    private async Task<AudioClip> WindowsAsync(string text, string? voice, int rate, CancellationToken ct)
    {
        try
        {
            return await _windows.SynthesizeAsync(text, voice, rate, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("Голос Windows", ex);
            State = VoiceState.Unavailable;
            throw;
        }
    }

    private string PreferredPiperVoice()
    {
        var voices = _piper.InstalledVoices();
        return voices.FirstOrDefault(v => v.Contains("irina", StringComparison.Ordinal)) ?? voices[0];
    }

    private AudioClip? TryGetCached(string key)
    {
        lock (_cacheLock) return _cache.TryGetValue(key, out var clip) ? clip : null;
    }

    private void AddToCache(string key, AudioClip clip)
    {
        lock (_cacheLock)
        {
            if (_cache.ContainsKey(key)) return;
            _cache[key] = clip;
            _cacheOrder.Enqueue(key);
            while (_cacheOrder.Count > CacheLimit) _cache.Remove(_cacheOrder.Dequeue());
        }
    }
}
