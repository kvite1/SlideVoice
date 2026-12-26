using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SlideVoice.Models;

namespace SlideVoice.ViewModels;

public sealed record ScaleOption(double Value, string Title)
{
    public override string ToString() => Title;
}

/// <summary>
/// Настройки редактируются в копии и применяются по кнопке «Сохранить».
/// Исключение — включение и выключение подсказок: оно действует сразу.
/// </summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    private CancellationTokenSource? _previewCts;
    private bool _loading;

    public SettingsViewModel(ShellViewModel shell) : base(shell)
    {
        Voices = shell.Speech.GetVoices();
        HintVoices = Voices;   // те же два голоса: Денис и Ирина
        Load(shell.Settings);
    }

    public IReadOnlyList<VoiceOption> Voices { get; }
    public IReadOnlyList<VoiceOption> HintVoices { get; }

    public IReadOnlyList<ScaleOption> Scales { get; } = new[]
    {
        // До 200 %: ГОСТ Р 52872-2019, п. 1.4.4 — текст увеличивается вдвое без потери содержимого
        new ScaleOption(1.0, "Крупный (100 %)"),
        new ScaleOption(1.2, "Очень крупный (120 %)"),
        new ScaleOption(1.4, "Огромный (140 %)"),
        new ScaleOption(1.6, "160 %"),
        new ScaleOption(1.8, "180 %"),
        new ScaleOption(2.0, "Максимальный (200 %)"),
    };

    // Чтение презентации
    [ObservableProperty] private VoiceOption? _selectedVoice;
    [ObservableProperty] private double _rate;
    [ObservableProperty] private double _pitch;
    [ObservableProperty] private double _volume;
    [ObservableProperty] private double _slidePause;
    [ObservableProperty] private double _sentencePause;
    [ObservableProperty] private bool _readNotes;
    [ObservableProperty] private bool _readSlideNumbers;
    [ObservableProperty] private bool _skipHiddenSlides;

    // Картинки
    [ObservableProperty] private bool _readImageDescriptions;
    [ObservableProperty] private bool _readTextOnImages;
    [ObservableProperty] private bool _mentionUnlabeledImages;

    // Подсказки
    [ObservableProperty] private bool _voiceHints;
    [ObservableProperty] private VoiceOption? _selectedHintVoice;
    [ObservableProperty] private double _hintVolume;
    [ObservableProperty] private double _hintRate;
    [ObservableProperty] private bool _hintOnHover;
    [ObservableProperty] private bool _hintOnFocus;
    [ObservableProperty] private bool _hintMessages;
    [ObservableProperty] private bool _hintExplainPurpose;

    // Словарь произношения
    public ObservableCollection<PronunciationRule> Pronunciations { get; } = new();
    [ObservableProperty] private PronunciationRule? _selectedRule;
    [ObservableProperty] private string _newWord = "";
    [ObservableProperty] private string _newSayAs = "";

    private CancellationTokenSource? _sampleCts;

    // Интерфейс
    [ObservableProperty] private ScaleOption? _selectedScale;
    [ObservableProperty] private bool _animations;

    public override string Title => "Настройки";

    public override string HelpText =>
        "Настройки. Переходите между настройками клавишей Tab. Ползунки двигаются стрелками, " +
        "переключатели — пробелом. Подсказки настраиваются сразу. Остальное применится после кнопки Сохранить. " +
        "Escape или кнопка Назад слева вверху — выйти без сохранения.";

    public override string EntryAnnouncement => "Настройки. Для справки нажмите F1.";

    public override bool CanGoBack => true;

    public override void GoBack() => Shell.ShowHome();

    /// <summary>Подсказки включаются и выключаются сразу, без кнопки «Сохранить».</summary>
    partial void OnVoiceHintsChanged(bool value)
    {
        if (!_loading && value != Shell.HintsEnabled) Shell.SetHintsEnabled(value);
    }

    // Настройки озвучивания действий применяются сразу. Голос, громкость и скорость
    // после изменения сразу звучат примером — разницу слышно, даже если подсказки выключены.
    partial void OnHintVolumeChanged(double value) { ApplyHints(); PlaySampleSoon(); }
    partial void OnHintRateChanged(double value) { ApplyHints(); PlaySampleSoon(); }
    partial void OnSelectedHintVoiceChanged(VoiceOption? value) { ApplyHints(); PlaySampleSoon(); }
    partial void OnHintOnHoverChanged(bool value) => ApplyHints();
    partial void OnHintOnFocusChanged(bool value) => ApplyHints();
    partial void OnHintMessagesChanged(bool value) => ApplyHints();
    partial void OnHintExplainPurposeChanged(bool value) => ApplyHints();

    /// <summary>Пример звучит через полсекунды после того, как перестали двигать ползунок.</summary>
    private async void PlaySampleSoon()
    {
        if (_loading) return;
        _sampleCts?.Cancel();
        var cts = _sampleCts = new CancellationTokenSource();
        try { await Task.Delay(500, cts.Token); }
        catch (OperationCanceledException) { return; }
        Shell.Announcer.Demo(ToSettings().ForHints());
    }

    // ----- словарь произношения ------------------------------------------

    [RelayCommand]
    private void AddRule()
    {
        var word = NewWord.Trim();
        var sayAs = NewSayAs.Trim();
        if (word.Length == 0 || sayAs.Length == 0)
        {
            Notify("Введите слово и то, как его произносить.", error: true);
            return;
        }
        var existing = Pronunciations.FirstOrDefault(r => string.Equals(r.Word, word, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) Pronunciations.Remove(existing);
        var rule = new PronunciationRule { Word = word, SayAs = sayAs };
        Pronunciations.Add(rule);
        SelectedRule = rule;
        NewWord = NewSayAs = "";
        Notify($"Добавлено: {word} будет читаться как {sayAs}. Нажмите «Сохранить», чтобы правило действовало при чтении.");
    }

    [RelayCommand]
    private void RemoveRule()
    {
        if (SelectedRule is not { } rule)
        {
            Notify("Выберите правило в списке.", error: true);
            return;
        }
        Pronunciations.Remove(rule);
        Notify($"Правило для слова {rule.Word} удалено.");
    }

    /// <summary>Прослушать: новое слово (если введено) или выбранное правило.</summary>
    [RelayCommand]
    private async Task TestRuleAsync()
    {
        var settings = ToSettings();
        var text = NewWord.Trim().Length > 0 ? NewWord.Trim() : SelectedRule?.Word ?? "";
        if (NewWord.Trim().Length > 0 && NewSayAs.Trim().Length > 0)
            settings.Pronunciations.Add(new PronunciationRule { Word = NewWord.Trim(), SayAs = NewSayAs.Trim() });
        if (text.Length == 0)
        {
            Notify("Введите слово или выберите правило в списке.", error: true);
            return;
        }
        StopPreview();
        var cts = _previewCts = new CancellationTokenSource();
        try { await Shell.Narration.SayAsync(text, settings, cts.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Notify($"Ошибка синтезатора речи: {ex.Message}", error: true); }
    }

    private void ApplyHints()
    {
        if (_loading) return;
        Shell.UpdateSettings(s =>
        {
            s.HintVolume = (int)Math.Round(HintVolume);
            s.HintRate = (int)Math.Round(HintRate);
            s.HintVoiceId = SelectedHintVoice?.Id ?? NarrationSettings.SameAsNarration;
            s.HintOnHover = HintOnHover;
            s.HintOnFocus = HintOnFocus;
            s.HintMessages = HintMessages;
            s.HintExplainPurpose = HintExplainPurpose;
        });
    }

    [ObservableProperty]
    private bool _isDiagnosing;

    /// <summary>Проверяет, какие голоса работают на этом компьютере.</summary>
    [RelayCommand]
    private async Task DiagnoseAsync()
    {
        StopPreview();
        IsDiagnosing = true;
        ShowNotice("Проверяю голоса…");
        try
        {
            Notify(await Shell.Speech.DiagnoseAsync());
        }
        finally
        {
            IsDiagnosing = false;
        }
    }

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
    private void PreviewHints()
    {
        StopPreview();
        Shell.Announcer.Demo(ToSettings().ForHints());
    }

    [RelayCommand]
    private void Save()
    {
        StopPreview();
        Shell.ReplaceSettings(ToSettings());
        Shell.ShowHome();
        Shell.Announcer.Say("Настройки сохранены.");
    }

    [RelayCommand]
    private void Reset()
    {
        var defaults = new NarrationSettings { VoiceHints = VoiceHints };
        Load(defaults);
        Notify("Восстановлены стандартные значения. Нажмите «Сохранить», чтобы применить их.");
    }

    public override void OnLeaving() => StopPreview();

    private void StopPreview()
    {
        _previewCts?.Cancel();
        _previewCts = null;
        Shell.Narration.Stop();
    }

    private void Load(NarrationSettings s)
    {
        _loading = true;
        SelectedVoice = FindVoice(s.VoiceId);
        Rate = s.Rate;
        Pitch = s.Pitch;
        Volume = s.Volume;
        SlidePause = s.SlidePause;
        SentencePause = s.SentencePause;
        ReadNotes = s.ReadNotes;
        ReadSlideNumbers = s.ReadSlideNumbers;
        SkipHiddenSlides = s.SkipHiddenSlides;

        ReadImageDescriptions = s.ReadImageDescriptions;
        ReadTextOnImages = s.ReadTextOnImages;
        MentionUnlabeledImages = s.MentionUnlabeledImages;

        VoiceHints = s.VoiceHints;
        // Пустой голос подсказок означает «как у чтения»
        SelectedHintVoice = string.IsNullOrEmpty(s.HintVoiceId) ? SelectedVoice : FindVoice(s.HintVoiceId);
        HintVolume = s.HintVolume;
        HintRate = s.HintRate;
        HintOnHover = s.HintOnHover;
        HintOnFocus = s.HintOnFocus;
        HintMessages = s.HintMessages;
        HintExplainPurpose = s.HintExplainPurpose;

        Pronunciations.Clear();
        foreach (var rule in s.Pronunciations ?? new List<PronunciationRule>())
            Pronunciations.Add(new PronunciationRule { Word = rule.Word, SayAs = rule.SayAs });

        SelectedScale = Scales.OrderBy(o => Math.Abs(o.Value - s.UiScale)).First();
        Animations = s.Animations;
        _loading = false;
    }

    /// <summary>Голос по сохранённому коду; незнакомые (из старых версий) заменяются Ириной.</summary>
    private VoiceOption? FindVoice(string? id) =>
        Voices.FirstOrDefault(v => v.Id == id)
        ?? Voices.FirstOrDefault(v => v.Id == Shell.Speech.DefaultVoiceId)
        ?? Voices.FirstOrDefault();

    private NarrationSettings ToSettings() => new()
    {
        VoiceId = SelectedVoice?.Id ?? NarrationSettings.DefaultVoiceId,
        Rate = (int)Math.Round(Rate),
        Pitch = (int)Math.Round(Pitch),
        Volume = (int)Math.Round(Volume),
        SlidePause = Math.Round(SlidePause, 1),
        SentencePause = Math.Round(SentencePause, 1),
        ReadNotes = ReadNotes,
        ReadSlideNumbers = ReadSlideNumbers,
        SkipHiddenSlides = SkipHiddenSlides,

        ReadImageDescriptions = ReadImageDescriptions,
        ReadTextOnImages = ReadTextOnImages,
        MentionUnlabeledImages = MentionUnlabeledImages,

        VoiceHints = VoiceHints,
        HintVoiceId = SelectedHintVoice?.Id ?? NarrationSettings.SameAsNarration,
        HintVolume = (int)Math.Round(HintVolume),
        HintRate = (int)Math.Round(HintRate),
        HintOnHover = HintOnHover,
        HintOnFocus = HintOnFocus,
        HintMessages = HintMessages,
        HintExplainPurpose = HintExplainPurpose,
        Pronunciations = Pronunciations.Select(r => new PronunciationRule { Word = r.Word, SayAs = r.SayAs }).ToList(),

        UiScale = SelectedScale?.Value ?? 1.0,
        Animations = Animations,
        MigratedToV22 = true,
        MigratedToV23 = true,
    };
}
