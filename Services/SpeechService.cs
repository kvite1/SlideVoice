using SlideVoice.Models;

namespace SlideVoice.Services;

/// <summary>Какой голос сейчас реально звучит.</summary>
public enum VoiceState
{
    Checking,
    Local,            // естественный голос Piper на компьютере
    WindowsFallback,  // запасной голос Windows
    Unavailable,
}

/// <summary>
/// Единая точка синтеза речи: Денис или Ирина (Piper, без интернета).
/// Если Piper почему-то не запустился, звучит запасной голос Windows.
/// Короткие фразы кэшируются — подсказки со второго раза звучат мгновенно.
/// </summary>
public sealed class SpeechService
{
    public const string PiperPrefix = "piper:";
    public const string WindowsPrefix = "windows:";

    private const int CacheLimit = 400;
    private const int CacheableLength = 300;

    /// <summary>В программе только два голоса — оба естественные и работают без интернета.</summary>
    private static readonly (string Voice, string Title)[] Voices =
    {
        ("ru_RU-denis-medium", "Денис — естественный мужской, без интернета"),
        ("ru_RU-irina-medium", "Ирина — естественный женский, без интернета"),
    };

    private readonly PiperVoiceEngine _piper = new();
    private readonly WindowsVoiceEngine _windows = new();
    private readonly Dictionary<string, AudioClip> _cache = new();
    private readonly Queue<string> _cacheOrder = new();
    private readonly object _cacheLock = new();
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

    /// <summary>Голос по умолчанию — Ирина.</summary>
    public string DefaultVoiceId => PiperPrefix + "ru_RU-irina-medium";

    /// <summary>Денис и Ирина. Если голоса не встроились в сборку — запасные голоса Windows, чтобы программа работала.</summary>
    public IReadOnlyList<VoiceOption> GetVoices()
    {
        var installed = _piper.InstalledVoices();
        var voices = Voices.Where(v => installed.Contains(v.Voice))
            .Select(v => new VoiceOption(PiperPrefix + v.Voice, v.Title)).ToList();
        if (voices.Count == 0)
            voices.AddRange(_windows.InstalledVoices()
                .Select(v => new VoiceOption(WindowsPrefix + v.Name, $"{v.Name} — запасной голос Windows")));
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
        {
            foreach (var (voice, title) in Voices)
                await Check(title.Split(' ')[0], () => _piper.SynthesizeAsync("Проверка.", voice, 0, CancellationToken.None));
        }
        else
            lines.Add("Денис и Ирина: не встроены в эту сборку программы. " +
                      "Проверьте на GitHub, что шаг «Голоса без интернета (Piper)» завершился зелёной галочкой.");

        await Check("Запасной голос Windows", () => _windows.SynthesizeAsync("Проверка.", null, 0, CancellationToken.None));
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
        // Голос Windows — только если Денис и Ирина не встроены в сборку
        if (voiceId.StartsWith(WindowsPrefix, StringComparison.Ordinal) && !_piper.IsAvailable)
            return (await WindowsAsync(text, voiceId[WindowsPrefix.Length..], settings.Rate, ct), true);

        // Денис или Ирина; старые настройки с другими голосами тоже читаются Ириной
        var voice = voiceId.StartsWith(PiperPrefix, StringComparison.Ordinal) ? voiceId[PiperPrefix.Length..] : PreferredPiperVoice();
        if (_piper.IsAvailable)
        {
            var local = await TryPiperAsync(text, voice, settings.Rate, ct);
            if (local is not null) return (local, true);
        }

        // Запасной вариант, если Piper не запустился: голос Windows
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
        return voices.FirstOrDefault(v => v.Contains("irina", StringComparison.Ordinal))
               ?? voices.FirstOrDefault() ?? "ru_RU-irina-medium";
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
