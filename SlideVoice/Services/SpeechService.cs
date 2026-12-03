using SlideVoice.Models;

namespace SlideVoice.Services;

/// <summary>Какой голос сейчас реально звучит.</summary>
public enum VoiceState
{
    Checking,
    Neural,
    WindowsFallback,
    Unavailable,
}

/// <summary>
/// Единая точка синтеза речи: выбирает движок по голосу, кэширует короткие фразы
/// (подсказки звучат мгновенно со второго раза) и при отсутствии интернета
/// автоматически переходит на голос Windows.
/// </summary>
public sealed class SpeechService
{
    private const string NeuralPrefix = "neural:";
    private const string WindowsPrefix = "windows:";
    private const int CacheLimit = 400;
    private const int CacheableLength = 300;
    private static readonly TimeSpan OfflineRetryDelay = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Мультиязычные голоса — разговорные, с живой интонацией, ближе всего к голосам
    /// ИИ-ассистентов; хорошо говорят по-русски. Светлана и Дмитрий — классические русские голоса.
    /// </summary>
    private static readonly (string Voice, string Title)[] NeuralVoices =
    {
        ("en-US-AvaMultilingualNeural", "Ава — живой разговорный женский, как у ИИ-ассистентов"),
        ("en-US-AndrewMultilingualNeural", "Эндрю — живой разговорный мужской, как у ИИ-ассистентов"),
        ("en-US-EmmaMultilingualNeural", "Эмма — тёплый мягкий женский"),
        ("en-US-BrianMultilingualNeural", "Брайан — спокойный мужской"),
        ("ru-RU-SvetlanaNeural", "Светлана — классический русский женский"),
        ("ru-RU-DmitryNeural", "Дмитрий — классический русский мужской"),
    };

    private readonly NeuralVoiceEngine _neural = new();
    private readonly WindowsVoiceEngine _windows = new();
    private readonly SemaphoreSlim _neuralGate = new(3, 3);   // не больше трёх запросов к сервису одновременно
    private readonly Dictionary<string, AudioClip> _cache = new();
    private readonly Queue<string> _cacheOrder = new();
    private readonly object _cacheLock = new();
    private DateTime _offlineUntil = DateTime.MinValue;
    private VoiceState _state = VoiceState.Checking;

    /// <summary>Меняется, когда голос переключается между нейросетевым и голосом Windows.</summary>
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

    public bool IsOffline => DateTime.UtcNow < _offlineUntil;

    public IReadOnlyList<VoiceOption> GetVoices()
    {
        var voices = NeuralVoices.Select(v => new VoiceOption(NeuralPrefix + v.Voice, v.Title)).ToList();
        voices.AddRange(_windows.InstalledVoices()
            .Select(v => new VoiceOption(WindowsPrefix + v.Name, $"{v.Name} — голос Windows ({v.Culture}), без интернета")));
        return voices;
    }

    /// <summary>Проверка связи при запуске: заодно готовит в кэше первую фразу.</summary>
    public async Task WarmUpAsync(NarrationSettings settings)
    {
        try { await SynthesizeAsync("Готово.", settings, CancellationToken.None); }
        catch (Exception ex) { Log.Error("Проверка голоса", ex); }
    }

    public async Task<AudioClip> SynthesizeAsync(string text, NarrationSettings settings, CancellationToken ct)
    {
        var key = $"{settings.VoiceId}|{settings.Rate}|{settings.Pitch}|{text}";
        if (text.Length <= CacheableLength && TryGetCached(key) is { } cached) return cached;

        var (clip, asRequested) = await SynthesizeUncachedAsync(text, settings, ct);
        // Запасной голос не кэшируем: когда интернет вернётся, фраза прозвучит выбранным голосом
        if (asRequested && text.Length <= CacheableLength) AddToCache(key, clip);
        return clip;
    }

    private async Task<(AudioClip Clip, bool AsRequested)> SynthesizeUncachedAsync(
        string text, NarrationSettings settings, CancellationToken ct)
    {
        var id = settings.VoiceId ?? NarrationSettings.DefaultVoiceId;

        if (id.StartsWith(WindowsPrefix, StringComparison.Ordinal))
            return (await WindowsAsync(text, id[WindowsPrefix.Length..], settings.Rate, ct), true);

        var voice = id.StartsWith(NeuralPrefix, StringComparison.Ordinal) ? id[NeuralPrefix.Length..] : NeuralVoices[0].Voice;
        if (!IsOffline)
        {
            await _neuralGate.WaitAsync(ct);
            try
            {
                var mp3 = await _neural.SynthesizeAsync(text, voice, settings.Rate * 5, settings.Pitch * 2, ct);
                var clip = await Task.Run(() => AudioClip.FromMp3(mp3), ct);
                State = VoiceState.Neural;
                return (clip, true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Нет интернета, сервис недоступен или истекло время ожидания —
                // минуту работаем на голосе Windows, потом пробуем снова
                Log.Error("Нейросетевой голос", ex);
                _offlineUntil = DateTime.UtcNow + OfflineRetryDelay;
            }
            finally
            {
                _neuralGate.Release();
            }
        }

        var fallback = await WindowsAsync(text, null, settings.Rate, ct);
        State = VoiceState.WindowsFallback;
        return (fallback, false);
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
