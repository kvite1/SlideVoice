using SlideVoice.Models;

namespace SlideVoice.Services;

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

    private static readonly (string Voice, string Title)[] NeuralVoices =
    {
        ("ru-RU-SvetlanaNeural", "Светлана — нейросетевой, мягкий женский"),
        ("ru-RU-DmitryNeural", "Дмитрий — нейросетевой, спокойный мужской"),
    };

    private readonly NeuralVoiceEngine _neural = new();
    private readonly WindowsVoiceEngine _windows = new();
    private readonly Dictionary<string, AudioClip> _cache = new();
    private readonly Queue<string> _cacheOrder = new();
    private readonly object _cacheLock = new();
    private DateTime _offlineUntil = DateTime.MinValue;

    /// <summary>Сообщает, что нейросетевой голос недоступен и используется голос Windows.</summary>
    public event EventHandler? WentOffline;

    public bool IsOffline => DateTime.UtcNow < _offlineUntil;

    public IReadOnlyList<VoiceOption> GetVoices()
    {
        var voices = NeuralVoices.Select(v => new VoiceOption(NeuralPrefix + v.Voice, v.Title)).ToList();
        voices.AddRange(_windows.InstalledVoices()
            .Select(v => new VoiceOption(WindowsPrefix + v.Name, $"{v.Name} — голос Windows ({v.Culture}), без интернета")));
        return voices;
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

    private async Task<(AudioClip Clip, bool AsRequested)> SynthesizeUncachedAsync(string text, NarrationSettings settings, CancellationToken ct)
    {
        var id = settings.VoiceId ?? NarrationSettings.DefaultVoiceId;

        if (id.StartsWith(WindowsPrefix, StringComparison.Ordinal))
            return (await _windows.SynthesizeAsync(text, id[WindowsPrefix.Length..], settings.Rate, ct), true);

        var voice = id.StartsWith(NeuralPrefix, StringComparison.Ordinal) ? id[NeuralPrefix.Length..] : NeuralVoices[0].Voice;
        if (!IsOffline)
        {
            try
            {
                var mp3 = await _neural.SynthesizeAsync(text, voice, settings.Rate * 5, settings.Pitch * 2, ct);
                return (await Task.Run(() => AudioClip.FromMp3(mp3), ct), true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Нет интернета или сервис недоступен — минуту работаем на голосе Windows
                _offlineUntil = DateTime.UtcNow + OfflineRetryDelay;
                WentOffline?.Invoke(this, EventArgs.Empty);
            }
        }
        return (await _windows.SynthesizeAsync(text, null, settings.Rate, ct), false);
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
