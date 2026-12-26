using System.ComponentModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SlideVoice.Accessibility;
using SlideVoice.Models;
using SlideVoice.Services;

namespace SlideVoice.ViewModels;

/// <summary>Открытая презентация — сохраняется при переходах между экранами.</summary>
public sealed class PresentationSession
{
    public required string Path { get; init; }
    /// <summary>Слайды; обновляются, когда распознан текст на картинках.</summary>
    public required IReadOnlyList<SlideContent> Slides { get; set; }
    public int SelectedIndex { get; set; }
}

/// <summary>Корень приложения: сервисы, текущий пользователь, навигация и голосовые подсказки.</summary>
public sealed partial class ShellViewModel : ObservableObject, IDisposable
{
    private NarrationSettings _guestSettings;
    private bool _offlineNoticeShown;

    [ObservableProperty]
    private string _voiceStatus = "Голос: проверка…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoBack), nameof(WindowTitle))]
    private PageViewModel? _currentPage;

    [ObservableProperty]
    private double _uiScale = 1.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HintsCaption))]
    private bool _hintsEnabled = true;

    public ShellViewModel(AccountService accounts, SpeechService speech, NarrationService narration, Announcer announcer)
    {
        Accounts = accounts;
        _guestSettings = accounts.LoadDeviceSettings();
        Speech = speech;
        Narration = narration;
        Announcer = announcer;
        speech.StateChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(new Action(OnVoiceStateChanged));
        ApplySettings();
        _ = speech.WarmUpAsync(Settings);
        CurrentPage = new SplashViewModel(this);
        Announcer.Say(CurrentPage.EntryAnnouncement);
    }

    public AccountService Accounts { get; }
    public SpeechService Speech { get; }
    public NarrationService Narration { get; }
    public Announcer Announcer { get; }

    public UserAccount? CurrentUser { get; private set; }
    public NarrationSettings Settings => CurrentUser?.Settings ?? _guestSettings;
    public PresentationSession? Session { get; set; }

    public bool CanGoBack => CurrentPage?.CanGoBack == true;

    /// <summary>
    /// Заголовок окна называет текущий экран — его первым произносит диктор
    /// и показывают панель задач и Alt+Tab (ГОСТ Р 52872-2019, п. 2.4.2).
    /// </summary>
    public string WindowTitle => string.IsNullOrEmpty(CurrentPage?.Title)
        ? "SlideVoice — озвучивание презентаций"
        : $"{CurrentPage.Title} — SlideVoice";
    public string HintsCaption => HintsEnabled ? "Подсказки: ВКЛ" : "Подсказки: ВЫКЛ";

    // ----- навигация -------------------------------------------------------

    public void ShowAuth(bool register = false, bool animate = false) =>
        Navigate(new AuthViewModel(this, register, animate));

    public void ShowHome(string? greeting = null, string? openPath = null) =>
        Navigate(new HomeViewModel(this, greeting, openPath));
    public void ShowSettings() => Navigate(new SettingsViewModel(this));
    public void ShowProfile() => Navigate(new ProfileViewModel(this));

    /// <param name="remember">Запомнить вход на этом компьютере.</param>
    public void SignIn(UserAccount account, bool remember)
    {
        CurrentUser = account;
        if (remember) SessionStore.Save(Accounts.CreateRememberToken(account));
        else ForgetSession(account);
        ApplySettings();
        ShowHome($"Здравствуйте, {account.DisplayName}!");
    }

    /// <summary>
    /// После заставки: если вход запомнен — сразу главный экран, иначе экран входа.
    /// </summary>
    public void AfterSplash()
    {
        var token = SessionStore.Load();
        var account = token is null ? null : Accounts.FindByRememberToken(token);
        if (account is null)
        {
            if (token is not null) SessionStore.Clear();   // ключ отозван — файл больше не нужен
            ShowAuth(animate: true);
            return;
        }
        CurrentUser = account;
        ApplySettings();
        ShowHome($"С возвращением, {account.DisplayName}!");
    }

    public void SignOut()
    {
        if (CurrentUser is { } user) ForgetSession(user);
        CurrentUser = null;
        Session = null;
        _guestSettings = Accounts.LoadDeviceSettings();
        ApplySettings();
        ShowAuth();
    }

    public void ApplySettings()
    {
        UiScale = Settings.UiScale;
        Motion.Apply(Settings.Animations);
        Announcer.Apply(Settings);
        HintsEnabled = Settings.VoiceHints;
    }

    [RelayCommand]
    private void GoBack()
    {
        if (CurrentPage is { CanGoBack: true } page) page.GoBack();
    }

    [RelayCommand]
    private void Help() => Announcer.SayAlways(CurrentPage?.HelpText ?? "");

    /// <summary>Включает или выключает голосовые подсказки (кнопка в верхней панели, F4).</summary>
    [RelayCommand]
    private void ToggleHints() => SetHintsEnabled(!HintsEnabled);

    /// <summary>
    /// Включает или выключает подсказки сразу и запоминает выбор — в профиле и для экранов до входа.
    /// При выключении голос замолкает мгновенно и больше ничего не произносит.
    /// </summary>
    public void SetHintsEnabled(bool enable)
    {
        UpdateSettings(s => s.VoiceHints = enable);
        if (enable) Announcer.Say("Голосовые подсказки включены.");
        CurrentPage?.ShowNotice(enable ? "Голосовые подсказки включены (F4 — выключить)."
                                       : "Голосовые подсказки выключены (F4 — включить).");
    }

    /// <summary>
    /// Подтверждение перед действием, которое нельзя отменить (ГОСТ Р 52872-2019, п. 3.3.4).
    /// Стандартное окно Windows: его читают все экранные дикторы, кнопка по умолчанию — «Нет».
    /// </summary>
    public bool Confirm(string question)
    {
        Announcer.Say(question + " Да или нет?");
        var owner = Application.Current?.MainWindow;
        var answer = owner is null
            ? MessageBox.Show(question, "SlideVoice — подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            : MessageBox.Show(owner, question, "SlideVoice — подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        Announcer.Stop();
        return answer == MessageBoxResult.Yes;
    }

    private void ForgetSession(UserAccount account)
    {
        Accounts.Forget(account);
        SessionStore.Clear();
    }

    /// <summary>Меняет сохранённые настройки, сразу применяет и запоминает их.</summary>
    public void UpdateSettings(Action<NarrationSettings> change)
    {
        var updated = Settings.Clone();
        change(updated);
        ReplaceSettings(updated);
    }

    /// <summary>Заменяет настройки целиком (кнопка «Сохранить» в настройках).</summary>
    public void ReplaceSettings(NarrationSettings updated)
    {
        if (CurrentUser is { } user) Accounts.SaveSettings(user, updated);
        else
        {
            _guestSettings = updated;
            Accounts.SaveDeviceSettings(updated);
        }
        ApplySettings();
    }

    /// <summary>Записывает в историю профиля, что и как озвучивалось.</summary>
    public void RecordHistory(string action)
    {
        if (CurrentUser is { } user && Session is { } session) Accounts.AddHistory(user, session.Path, action);
    }

    /// <summary>Замолчать сейчас (клавиша Ctrl) — подсказки при этом остаются включены.</summary>
    public void SilenceHints() => Announcer.Stop();

    /// <summary>Окно свёрнуто или перешли в другую программу — подсказки замолкают.</summary>
    public void SetWindowActive(bool active) => Announcer.Suspended = !active;

    private void Navigate(PageViewModel page)
    {
        if (CurrentPage is not null)
        {
            CurrentPage.OnLeaving();
            CurrentPage.PropertyChanged -= OnPagePropertyChanged;
        }
        CurrentPage = page;
        page.PropertyChanged += OnPagePropertyChanged;
        Announcer.Say(page.EntryAnnouncement);
    }

    private void OnPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PageViewModel.CanGoBack)) OnPropertyChanged(nameof(CanGoBack));
        if (e.PropertyName is nameof(PageViewModel.Title) or nameof(AuthViewModel.Heading)) OnPropertyChanged(nameof(WindowTitle));
    }

    private void OnVoiceStateChanged()
    {
        VoiceStatus = Speech.State switch
        {
            VoiceState.Local => "Голос: естественный",
            VoiceState.WindowsFallback => "Голос: запасной Windows",
            VoiceState.Unavailable => "Голос: недоступен",
            _ => "Голос: проверка…",
        };
        if (Speech.State == VoiceState.WindowsFallback && !_offlineNoticeShown)
        {
            _offlineNoticeShown = true;
            CurrentPage?.ShowNotice("Выбранный голос сейчас недоступен — используется запасной голос Windows. " +
                                    "Проверить голоса можно в настройках.");
        }
        else if (Speech.State == VoiceState.Unavailable)
        {
            CurrentPage?.ShowNotice($"Синтезатор речи не работает. Подробности в журнале: {Log.FilePath}");
        }
    }

    public void Dispose()
    {
        CurrentPage?.OnLeaving();
        Narration.Dispose();
        Announcer.Dispose();
    }
}

/// <summary>Базовый класс экрана: справка, кнопка «Назад», сообщение пользователю.</summary>
public abstract partial class PageViewModel : ObservableObject
{
    protected PageViewModel(ShellViewModel shell) => Shell = shell;

    protected ShellViewModel Shell { get; }

    /// <summary>Название экрана для заголовка окна.</summary>
    public virtual string Title => "";

    /// <summary>Что произносится по F1.</summary>
    public abstract string HelpText { get; }

    /// <summary>Что произносится при открытии экрана.</summary>
    public virtual string EntryAnnouncement => "";

    /// <summary>Показывать ли кнопку «Назад» в левом верхнем углу.</summary>
    public virtual bool CanGoBack => false;

    public virtual void GoBack() { }

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _isError;

    /// <summary>Сообщение без озвучивания (например, о работе без интернета).</summary>
    public void ShowNotice(string text)
    {
        Message = text;
        IsError = false;
    }

    protected void Notify(string text, bool error = false)
    {
        Message = text;
        IsError = error;
        Shell.Announcer.Say(text);
    }

    protected void Notify(OperationResult result, string successText)
    {
        if (result.Success) Notify(successText);
        else Notify(result.Error ?? "Неизвестная ошибка.", error: true);
    }

    /// <summary>Вызывается при уходе с экрана — для остановки фоновой работы.</summary>
    public virtual void OnLeaving() { }
}

public sealed class SplashViewModel : PageViewModel
{
    public SplashViewModel(ShellViewModel shell) : base(shell) { }

    public override string Title => "Заставка";
    public override string HelpText => "Заставка. Нажмите любую клавишу, чтобы продолжить.";
    public override string EntryAnnouncement => "СлайдВойс. Озвучивание презентаций.";

    public void Complete() => Shell.AfterSplash();
}
