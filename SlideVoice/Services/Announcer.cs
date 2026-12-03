using SlideVoice.Models;

namespace SlideVoice.Services;

/// <summary>
/// Голосовые подсказки интерфейса: свой голос, громкость и скорость (настраиваются отдельно
/// от чтения презентации) и свой плеер, чтобы подсказки не смешивались с чтением слайдов.
/// </summary>
public sealed class Announcer : IDisposable
{
    private readonly SpeechService _speech;
    private readonly AudioPlayer _player = new();
    private CancellationTokenSource? _cts;
    private bool _importantPlaying;
    private bool _suspended;

    public Announcer(SpeechService speech) => _speech = speech;

    /// <summary>Настройки синтеза подсказок (голос, скорость, громкость подсказок).</summary>
    public NarrationSettings Settings { get; private set; } = new NarrationSettings().ForHints();

    /// <summary>Подсказки включены (кнопка в верхней панели, F4).</summary>
    public bool Enabled { get; private set; } = true;

    /// <summary>Озвучивать элементы при наведении мыши.</summary>
    public bool OnHover { get; private set; } = true;

    /// <summary>Озвучивать элементы при переходе клавишей Tab.</summary>
    public bool OnFocus { get; private set; } = true;

    /// <summary>Сообщать о действиях программы (открыт файл, сохранено, ошибки).</summary>
    public bool Messages { get; private set; } = true;

    /// <summary>Добавлять к названию элемента его назначение.</summary>
    public bool ExplainPurpose { get; private set; } = true;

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

    public void Apply(NarrationSettings settings)
    {
        Settings = settings.ForHints();
        OnHover = settings.HintOnHover;
        OnFocus = settings.HintOnFocus;
        Messages = settings.HintMessages;
        ExplainPurpose = settings.HintExplainPurpose;
        Enabled = settings.VoiceHints;
        if (!Enabled) Stop();   // выключили — замолкаем сразу, даже посреди фразы
    }

    /// <summary>Важное сообщение (результат, ошибка, смена экрана). Подсказки его не перебивают.</summary>
    public void Say(string text)
    {
        if (Messages) Speak(text, Settings, important: true, force: false);
    }

    /// <summary>Справка по F1 — звучит, даже если подсказки выключены.</summary>
    public void SayAlways(string text) => Speak(text, Settings, important: true, force: true);

    /// <summary>Пример звучания подсказок с ещё не сохранёнными настройками.</summary>
    public void Demo(NarrationSettings hintSettings) =>
        Speak("Настройки. Открывает настройки голоса и интерфейса.", hintSettings, important: true, force: true);

    /// <summary>Название элемента при фокусе или наведении.</summary>
    public void Hint(string text)
    {
        if (_importantPlaying) return;
        Speak(text, Settings, important: false, force: false);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        _importantPlaying = false;
        _player.Stop();
    }

    private async void Speak(string text, NarrationSettings settings, bool important, bool force)
    {
        if (string.IsNullOrWhiteSpace(text) || Muted || Suspended) return;
        if (!force && (!Enabled || settings.Volume <= 0)) return;

        Stop();
        var cts = new CancellationTokenSource();
        _cts = cts;
        _importantPlaying = important;
        try
        {
            // Синтез не отменяем, даже если пользователь уже перешёл к другой кнопке:
            // фраза попадёт в кэш, а при отсутствии связи сервис успеет переключиться на голос Windows.
            // Отменяется только воспроизведение устаревшей подсказки.
            var clip = await _speech.SynthesizeAsync(text, settings, CancellationToken.None);
            if (cts.IsCancellationRequested || Suspended || (!force && !Enabled)) return;
            await _player.PlayAsync(clip, settings.Volume / 100.0, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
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
