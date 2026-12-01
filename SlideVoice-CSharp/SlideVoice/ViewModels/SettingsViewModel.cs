using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SlideVoice.Models;

namespace SlideVoice.ViewModels;

public sealed record ScaleOption(double Value, string Title)
{
    public override string ToString() => Title;
}

/// <summary>Настройки редактируются в копии и применяются только по кнопке «Сохранить».</summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    private CancellationTokenSource? _previewCts;

    public SettingsViewModel(ShellViewModel shell) : base(shell)
    {
        Voices = shell.Speech.GetVoices();
        Load(shell.Settings);
    }

    public IReadOnlyList<VoiceOption> Voices { get; }

    public IReadOnlyList<ScaleOption> Scales { get; } = new[]
    {
        new ScaleOption(1.0, "Крупный (100 %)"),
        new ScaleOption(1.2, "Очень крупный (120 %)"),
        new ScaleOption(1.4, "Огромный (140 %)"),
    };

    [ObservableProperty] private double _rate;
    [ObservableProperty] private double _pitch;
    [ObservableProperty] private double _volume;
    [ObservableProperty] private double _slidePause;
    [ObservableProperty] private double _sentencePause;
    [ObservableProperty] private VoiceOption? _selectedVoice;
    [ObservableProperty] private ScaleOption? _selectedScale;
    [ObservableProperty] private bool _readNotes;
    [ObservableProperty] private bool _readSlideNumbers;
    [ObservableProperty] private bool _readImageDescriptions;
    [ObservableProperty] private bool _skipHiddenSlides;
    [ObservableProperty] private bool _voiceHints;

    public override string HelpText =>
        "Настройки. Переходите между настройками клавишей Tab. Ползунки двигаются стрелками, " +
        "переключатели — пробелом. Кнопка Прослушать озвучит пример с новыми настройками. " +
        "Не забудьте нажать Сохранить. Escape или кнопка Назад слева вверху — выйти без сохранения.";

    public override bool CanGoBack => true;

    public override void GoBack() => Shell.ShowHome();

    public override string EntryAnnouncement => "Настройки озвучки. Для справки нажмите F1.";

    [RelayCommand]
    private async Task PreviewAsync()
    {
        StopPreview();
        var cts = _previewCts = new CancellationTokenSource();
        try
        {
            Shell.Announcer.Stop();
            await Shell.Narration.PreviewAsync(ToSettings(), cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Notify($"Ошибка синтезатора речи: {ex.Message}", error: true); }
    }

    [RelayCommand]
    private void Save()
    {
        StopPreview();
        if (Shell.CurrentUser is { } user) Shell.Accounts.SaveSettings(user, ToSettings());
        Shell.ApplySettings();
        Shell.ShowHome();
        Shell.Announcer.Say("Настройки сохранены.");
    }

    [RelayCommand]
    private void Reset()
    {
        Load(new NarrationSettings());
        Notify("Восстановлены стандартные значения. Нажмите Сохранить, чтобы применить их.");
    }

    public override void OnLeaving() => StopPreview();

    private void StopPreview()
    {
        _previewCts?.Cancel();
        _previewCts = null;
    }

    private void Load(NarrationSettings s)
    {
        Rate = s.Rate;
        Pitch = s.Pitch;
        Volume = s.Volume;
        SlidePause = s.SlidePause;
        SentencePause = s.SentencePause;
        SelectedVoice = Voices.FirstOrDefault(v => v.Id == s.VoiceId) ?? Voices[0];
        SelectedScale = Scales.OrderBy(o => Math.Abs(o.Value - s.UiScale)).First();
        ReadNotes = s.ReadNotes;
        ReadSlideNumbers = s.ReadSlideNumbers;
        ReadImageDescriptions = s.ReadImageDescriptions;
        SkipHiddenSlides = s.SkipHiddenSlides;
        VoiceHints = s.VoiceHints;
    }

    private NarrationSettings ToSettings() => new()
    {
        Rate = (int)Math.Round(Rate),
        Pitch = (int)Math.Round(Pitch),
        Volume = (int)Math.Round(Volume),
        SlidePause = Math.Round(SlidePause, 1),
        SentencePause = Math.Round(SentencePause, 1),
        VoiceId = SelectedVoice?.Id ?? NarrationSettings.DefaultVoiceId,
        UiScale = SelectedScale?.Value ?? 1.0,
        ReadNotes = ReadNotes,
        ReadSlideNumbers = ReadSlideNumbers,
        ReadImageDescriptions = ReadImageDescriptions,
        SkipHiddenSlides = SkipHiddenSlides,
        VoiceHints = VoiceHints,
    };
}
