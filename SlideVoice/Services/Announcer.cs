using System.Speech.Synthesis;
using SlideVoice.Models;

namespace SlideVoice.Services;

/// <summary>
/// Голосовые подсказки интерфейса. Отдельный синтезатор, чтобы подсказки
/// не смешивались с озвучиванием презентации.
/// </summary>
public sealed class Announcer : IDisposable
{
    private readonly SpeechSynthesizer? _synth;
    private Prompt? _important;

    public Announcer()
    {
        try
        {
            _synth = new SpeechSynthesizer();
            _synth.SetOutputToDefaultAudioDevice();
            _synth.SpeakCompleted += (_, e) =>
            {
                if (ReferenceEquals(e.Prompt, _important)) _important = null;
            };
        }
        catch (Exception)
        {
            _synth = null;   // в системе нет синтезатора — программа работает без подсказок
        }
    }

    /// <summary>Подсказки к элементам (при фокусе и наведении) включены.</summary>
    public bool HintsEnabled { get; set; } = true;

    /// <summary>Временно глушит все подсказки, например пока читается презентация.</summary>
    public bool Muted { get; set; }

    public void Apply(NarrationSettings settings)
    {
        HintsEnabled = settings.VoiceHints;
        if (_synth is null) return;
        _synth.Rate = Math.Clamp(settings.Rate, -10, 10);
        _synth.Volume = Math.Clamp(settings.Volume, 0, 100);
        if (string.IsNullOrEmpty(settings.VoiceName)) return;
        try { _synth.SelectVoice(settings.VoiceName); } catch (ArgumentException) { }
    }

    /// <summary>Важное сообщение (ошибка, результат, смена экрана). Подсказки его не перебивают.</summary>
    public void Say(string text)
    {
        if (_synth is null || Muted || string.IsNullOrWhiteSpace(text)) return;
        _synth.SpeakAsyncCancelAll();
        _important = new Prompt(text);
        _synth.SpeakAsync(_important);
    }

    /// <summary>Подсказка к элементу интерфейса — произносится, только если не звучит важное сообщение.</summary>
    public void Hint(string text)
    {
        if (_synth is null || Muted || !HintsEnabled || _important is not null) return;
        if (string.IsNullOrWhiteSpace(text)) return;
        _synth.SpeakAsyncCancelAll();
        _synth.SpeakAsync(text);
    }

    public void Stop()
    {
        _important = null;
        _synth?.SpeakAsyncCancelAll();
    }

    public void Dispose() => _synth?.Dispose();
}
