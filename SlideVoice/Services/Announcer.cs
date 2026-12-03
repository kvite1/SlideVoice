using SlideVoice.Models;

namespace SlideVoice.Services;

/// <summary>
/// Голосовые подсказки интерфейса. Тот же голос, что и для презентации,
/// но чуть тише; свой плеер, чтобы подсказки не смешивались с чтением слайдов.
/// </summary>
public sealed class Announcer : IDisposable
{
    private const double HintVolumeFactor = 0.85;

    private readonly SpeechService _speech;
    private readonly AudioPlayer _player = new();
    private CancellationTokenSource? _cts;
    private bool _importantPlaying;

    public Announcer(SpeechService speech) => _speech = speech;

    public NarrationSettings Settings { get; private set; } = new();

    /// <summary>Подсказки включены (переключатель в верхней панели, клавиша F4).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Глушит подсказки, пока читается презентация.</summary>
    public bool Muted { get; set; }

    /// <summary>Окно свёрнуто или неактивно — подсказки не звучат.</summary>
    public bool Suspended
    {
        get => _suspended;
        set
        {
            _suspended = value;
            if (value) Stop();
        }
    }
    private bool _suspended;

    public void Apply(NarrationSettings settings)
    {
        Settings = settings.Clone();
        Enabled = settings.VoiceHints;
    }

    /// <summary>Важное сообщение (результат, ошибка, смена экрана). Подсказки его не перебивают.</summary>
    public void Say(string text) => Speak(text, important: true, force: false);

    /// <summary>Справка по F1 — звучит, даже если подсказки выключены.</summary>
    public void SayAlways(string text) => Speak(text, important: true, force: true);

    /// <summary>Название элемента при фокусе или наведении.</summary>
    public void Hint(string text)
    {
        if (_importantPlaying) return;
        Speak(text, important: false, force: false);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        _importantPlaying = false;
        _player.Stop();
    }

    private async void Speak(string text, bool important, bool force)
    {
        if (string.IsNullOrWhiteSpace(text) || Muted || Suspended || (!Enabled && !force)) return;

        Stop();
        var cts = new CancellationTokenSource();
        _cts = cts;
        _importantPlaying = important;
        try
        {
            // Синтез не отменяем, даже если пользователь уже перешёл к другой кнопке:
            // фраза попадёт в кэш, а при отсутствии связи сервис успеет переключиться на голос Windows.
            // Отменяется только воспроизведение устаревшей подсказки.
            var clip = await _speech.SynthesizeAsync(text, Settings, CancellationToken.None);
            if (cts.IsCancellationRequested || Suspended) return;
            await _player.PlayAsync(clip, Settings.Volume / 100.0 * HintVolumeFactor, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // Подсказка не прозвучала — интерфейс продолжает работать, причина записана в журнал
            Log.Error("Подсказка", ex);
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
                _importantPlaying = false;
            }
            cts.Dispose();
        }
    }

    public void Dispose() => Stop();
}
