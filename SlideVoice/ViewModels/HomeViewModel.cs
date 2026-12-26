using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SlideVoice.Models;
using SlideVoice.Services;

namespace SlideVoice.ViewModels;

/// <summary>Слайд в списке на главном экране.</summary>
public sealed record SlideItem(int Index, SlideContent Content)
{
    public string Caption => $"{Content.Number}.  {(Content.Title.Length > 0 ? Content.Title : "Без заголовка")}"
                             + (Content.IsHidden ? "  (скрытый)" : "");
    public string FullText => SpeechText.Display(Content);
    public override string ToString() => $"Слайд {Caption}";
}

public sealed partial class HomeViewModel : PageViewModel
{
    private readonly string? _greeting;
    private CancellationTokenSource? _cts;
    private bool _isNarrating;
    private bool _singleSlideMode;

    public HomeViewModel(ShellViewModel shell, string? greeting, string? openPath = null) : base(shell)
    {
        _greeting = greeting;
        if (openPath is not null) _ = LoadFileAsync(openPath);          // «Открыть снова» из истории
        else if (shell.Session is { } session) LoadSession(session);
    }

    public ObservableCollection<SlideItem> Slides { get; } = new();

    public string UserName => Shell.CurrentUser?.DisplayName ?? "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SlideText))]
    private SlideItem? _selectedSlide;

    [ObservableProperty]
    private string _fileName = "Файл не выбран";

    [ObservableProperty]
    private string _status = "Откройте презентацию: Ctrl+O";

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isBusy;

    public bool IsIdle => !IsBusy;

    public string SlideText => SelectedSlide?.FullText ?? "Здесь появится текст выбранного слайда.";

    public override string Title => "Главная";

    public override string HelpText =>
        "Главный экран. Клавиши: Ctrl O — открыть презентацию. F5 — озвучить всю презентацию с начала. " +
        "Shift F5 — озвучить только выбранный слайд. Escape — остановить. " +
        "Page Down — следующий слайд, Page Up — предыдущий. " +
        "Ctrl S — сохранить озвучку в файл. F2 — настройки, F3 — профиль. F1 — эта справка.";

    public override string EntryAnnouncement =>
        (_greeting is null ? "" : _greeting + " ") + "Главный экран. Для справки нажмите F1.";

    partial void OnSelectedSlideChanged(SlideItem? value)
    {
        if (Shell.Session is { } session && value is not null) session.SelectedIndex = value.Index;
    }

    // ----- команды ---------------------------------------------------------

    [RelayCommand]
    private async Task OpenAsync()
    {
        CancelWork();
        var dialog = new OpenFileDialog
        {
            Title = "Выберите презентацию",
            Filter = PresentationReader.FileFilter,
        };
        if (dialog.ShowDialog() != true) return;
        await LoadFileAsync(dialog.FileName);
    }

    /// <summary>Читает презентацию из файла и показывает её слайды.</summary>
    private async Task LoadFileAsync(string path)
    {
        if (!File.Exists(path))
        {
            Notify($"Файл не найден: {path}. Возможно, его переместили или удалили.", error: true);
            return;
        }
        try
        {
            IsBusy = true;
            Status = "Читаю презентацию…";
            var slides = await Task.Run(() => PresentationReader.Read(path));
            if (slides.Count == 0)
            {
                Notify("В презентации нет слайдов.", error: true);
                return;
            }
            var session = new PresentationSession { Path = path, Slides = slides };
            Shell.Session = session;
            LoadSession(session);
            Progress = 0;
            var hidden = slides.Count(s => s.IsHidden);
            var images = slides.Sum(s => s.Visuals.Count(v => v.IsImage));
            Notify($"Презентация открыта. Слайдов: {slides.Count}" +
                   (hidden > 0 ? $", из них скрытых: {hidden}" : "") +
                   (images > 0 ? $", картинок: {images}" : "") + ". F5 — озвучить всю презентацию.");
            _ = RecognizeImagesAsync(session);
        }
        catch (Exception ex)   // повреждённый файл, нет доступа, не .pptx и т. п.
        {
            Notify($"Не удалось открыть файл: {ex.Message}", error: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Вся презентация с первого слайда до последнего.</summary>
    [RelayCommand]
    private void PlayAll()
    {
        if (!EnsureOpened()) return;
        Shell.RecordHistory("прослушана вся презентация");
        _ = NarrateAsync(0, singleSlide: false);
    }

    /// <summary>Только выбранный слайд.</summary>
    [RelayCommand]
    private void PlaySlide()
    {
        if (!EnsureOpened()) return;
        var slide = SelectedSlide ?? Slides[0];
        Shell.RecordHistory($"прослушан слайд {slide.Content.Number}");
        _ = NarrateAsync(slide.Index, singleSlide: true);
    }

    [RelayCommand]
    private void Stop()
    {
        if (_cts is null) return;
        CancelWork();
        Status = "Остановлено";
    }

    [RelayCommand]
    private void Next() => Step(+1);

    [RelayCommand]
    private void Previous() => Step(-1);

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (!EnsureOpened() || Shell.Session is not { } session) return;
        CancelWork();
        var dialog = new SaveFileDialog
        {
            Title = "Сохранить озвучку",
            Filter = "Аудио WAV (*.wav)|*.wav",
            FileName = Path.GetFileNameWithoutExtension(session.Path) + " — озвучка.wav",
        };
        if (dialog.ShowDialog() != true) return;

        var cts = BeginWork();
        try
        {
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                Progress = (double)p.Done / p.Total;
                Status = p.Done < p.Total ? $"Записываю слайд {p.Done + 1} из {p.Total}…" : "Сохраняю файл…";
            });
            var result = await Shell.Narration.ExportAsync(PlayableSlides(), Shell.Settings, dialog.FileName,
                                                            progress, cts.Token);
            EndWork(cts);
            Status = $"Сохранено: {Path.GetFileName(result.AudioPath)}";
            Shell.RecordHistory($"сохранена озвучка в файл {Path.GetFileName(result.AudioPath)} ({result.Duration:mm\\:ss})");
            Notify($"Готово. Длительность {result.Duration:mm\\:ss}. Рядом сохранены тайминги слайдов и субтитры.");
        }
        catch (OperationCanceledException)
        {
            EndWork(cts);
            Status = "Сохранение отменено";
        }
        catch (Exception ex)
        {
            EndWork(cts);
            Log.Error("Сохранение аудио", ex);
            Notify($"Не удалось сохранить аудио: {ex.Message}", error: true);
        }
    }

    [RelayCommand]
    private void OpenSettings() => Shell.ShowSettings();

    [RelayCommand]
    private void OpenProfile() => Shell.ShowProfile();

    [RelayCommand]
    private void SignOut() => Shell.SignOut();

    public override void OnLeaving() => CancelWork();

    // ----- озвучивание -----------------------------------------------------

    private async Task NarrateAsync(int start, bool singleSlide)
    {
        CancelWork();
        var startSlide = Slides[Math.Clamp(start, 0, Slides.Count - 1)].Content;
        // Отдельный слайд читается всегда, даже скрытый; вся презентация — по настройке «Пропускать скрытые»
        IReadOnlyList<SlideContent> slides = singleSlide ? new[] { startSlide } : PlayableSlides();
        var startInPlayable = Math.Max(0, slides.ToList().FindIndex(s => s.Number >= startSlide.Number));
        var cts = BeginWork();
        _isNarrating = true;
        _singleSlideMode = singleSlide;
        Shell.Announcer.Muted = true;   // подсказки не перебивают чтение
        var finished = false;
        try
        {
            var progress = new Progress<int>(i =>
            {
                var number = slides[i].Number;
                SelectedSlide = Slides.FirstOrDefault(s => s.Content.Number == number);
                Status = singleSlide ? $"Читаю слайд {number}…" : $"Читаю слайд {number} из {Slides.Count}…";
                Progress = singleSlide ? 0.5 : (i + 1.0) / slides.Count;
            });
            await Shell.Narration.NarrateAsync(slides, startInPlayable, slides.Count - 1, Shell.Settings,
                                               progress, cts.Token);
            finished = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Shell.Announcer.Muted = false;
            Log.Error("Чтение презентации", ex);
            Notify($"Ошибка синтезатора речи: {ex.Message}", error: true);
        }
        finally
        {
            if (EndWork(cts))
            {
                _isNarrating = false;
                Shell.Announcer.Muted = false;
            }
        }

        if (finished)
        {
            Progress = 1;
            Status = singleSlide ? $"Слайд {startSlide.Number} прочитан" : "Презентация озвучена полностью";
            Notify(singleSlide ? "Слайд прочитан." : "Презентация озвучена полностью.");
        }
    }

    private void Step(int delta)
    {
        if (!EnsureOpened()) return;
        var wasPlaying = _isNarrating;
        var wasSingle = _singleSlideMode;
        var index = Math.Clamp((SelectedSlide?.Index ?? 0) + delta, 0, Slides.Count - 1);
        CancelWork();
        SelectedSlide = Slides[index];
        if (wasPlaying) _ = NarrateAsync(index, wasSingle);
    }

    private IReadOnlyList<SlideContent> PlayableSlides()
    {
        var all = Slides.Select(s => s.Content);
        return (Shell.Settings.SkipHiddenSlides ? all.Where(s => !s.IsHidden) : all).ToList() is { Count: > 0 } list
            ? list
            : Slides.Select(s => s.Content).ToList();
    }

    // ----- картинки --------------------------------------------------------

    /// <summary>
    /// В фоне распознаёт текст на картинках без описания и добавляет его к слайдам.
    /// Презентацию можно слушать сразу: распознанное подхватится, как только будет готово.
    /// </summary>
    private async Task RecognizeImagesAsync(PresentationSession session)
    {
        if (!Shell.Settings.ReadTextOnImages) return;
        var pending = session.Slides
            .SelectMany((slide, index) => slide.Visuals
                .Select((visual, vi) => (index, vi, visual))
                .Where(x => x.visual.IsImage && x.visual.ImageData is not null
                            && x.visual.RecognizedText.Length == 0
                            && ImageTextRecognizer.CanRecognize(x.visual.ImageType)))
            .ToList();
        if (pending.Count == 0) return;

        var found = 0;
        for (var n = 0; n < pending.Count; n++)
        {
            if (!ReferenceEquals(Shell.Session, session)) return;     // открыли другую презентацию
            if (!IsBusy) Status = $"Распознаю текст на картинках: {n + 1} из {pending.Count}…";

            var (slideIndex, visualIndex, visual) = pending[n];
            string text;
            try { text = await ImageTextRecognizer.RecognizeAsync(visual.ImageData!); }
            catch (Exception ex) { Log.Error("Распознавание картинки", ex); continue; }
            if (text.Length == 0) continue;

            found++;
            var slide = session.Slides[slideIndex];
            var visuals = slide.Visuals.ToList();
            visuals[visualIndex] = visual with { RecognizedText = text };
            var updated = slide with { Visuals = visuals };
            var all = session.Slides.ToList();
            all[slideIndex] = updated;
            session.Slides = all;

            if (slideIndex < Slides.Count)
            {
                var wasSelected = SelectedSlide?.Index == slideIndex;
                Slides[slideIndex] = new SlideItem(slideIndex, updated);
                if (wasSelected) SelectedSlide = Slides[slideIndex];
            }
        }

        if (!IsBusy)
            Status = found > 0 ? $"Текст распознан на картинках: {found}. F5 — озвучить всю презентацию."
                               : $"Слайдов: {Slides.Count}. F5 — вся презентация, Shift+F5 — выбранный слайд.";
    }

    // ----- служебное -------------------------------------------------------

    private void LoadSession(PresentationSession session)
    {
        Slides.Clear();
        for (var i = 0; i < session.Slides.Count; i++) Slides.Add(new SlideItem(i, session.Slides[i]));
        FileName = Path.GetFileName(session.Path);
        SelectedSlide = Slides.ElementAtOrDefault(session.SelectedIndex) ?? Slides.FirstOrDefault();
        Status = $"Слайдов: {Slides.Count}. F5 — вся презентация, Shift+F5 — выбранный слайд.";
    }

    private bool EnsureOpened()
    {
        if (Slides.Count > 0) return true;
        Notify("Сначала откройте презентацию: Ctrl+O.", error: true);
        return false;
    }

    private CancellationTokenSource BeginWork()
    {
        var cts = new CancellationTokenSource();
        _cts = cts;
        IsBusy = true;
        return cts;
    }

    /// <summary>Завершает работу, если она всё ещё текущая. Возвращает true, если так.</summary>
    private bool EndWork(CancellationTokenSource cts)
    {
        if (!ReferenceEquals(_cts, cts)) return false;
        _cts = null;
        IsBusy = false;
        cts.Dispose();
        return true;
    }

    private void CancelWork()
    {
        if (_cts is null) return;
        _cts.Cancel();
        _cts = null;
        Shell.Narration.Stop();
        _isNarrating = false;
        IsBusy = false;
        Shell.Announcer.Muted = false;
    }
}
