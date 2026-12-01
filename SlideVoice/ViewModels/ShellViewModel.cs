using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SlideVoice.Models;
using SlideVoice.Services;

namespace SlideVoice.ViewModels;

/// <summary>Открытая презентация — сохраняется при переходах между экранами.</summary>
public sealed class PresentationSession
{
    public required string Path { get; init; }
    public required IReadOnlyList<SlideContent> Slides { get; init; }
    public int SelectedIndex { get; set; }
}

/// <summary>Корень приложения: сервисы, текущий пользователь и навигация между экранами.</summary>
public sealed partial class ShellViewModel : ObservableObject, IDisposable
{
    private static readonly NarrationSettings GuestSettings = new();

    [ObservableProperty]
    private PageViewModel? _currentPage;

    [ObservableProperty]
    private double _uiScale = 1.0;

    public ShellViewModel(AccountService accounts, NarrationService narration, Announcer announcer)
    {
        Accounts = accounts;
        Narration = narration;
        Announcer = announcer;
        CurrentPage = new SplashViewModel(this);
        Announcer.Say(CurrentPage.EntryAnnouncement);
    }

    public AccountService Accounts { get; }
    public NarrationService Narration { get; }
    public Announcer Announcer { get; }

    public UserAccount? CurrentUser { get; private set; }
    public NarrationSettings Settings => CurrentUser?.Settings ?? GuestSettings;
    public PresentationSession? Session { get; set; }

    // ----- навигация -------------------------------------------------------

    public void ShowAuth(bool register = false, bool animate = false) =>
        Navigate(new AuthViewModel(this, register, animate));

    public void ShowHome(string? greeting = null) => Navigate(new HomeViewModel(this, greeting));
    public void ShowSettings() => Navigate(new SettingsViewModel(this));
    public void ShowProfile() => Navigate(new ProfileViewModel(this));

    public void SignIn(UserAccount account)
    {
        CurrentUser = account;
        ApplySettings();
        ShowHome($"Здравствуйте, {account.DisplayName}!");
    }

    public void SignOut()
    {
        CurrentUser = null;
        Session = null;
        ApplySettings();
        ShowAuth();
    }

    public void ApplySettings()
    {
        UiScale = Settings.UiScale;
        Announcer.Apply(Settings);
    }

    private void Navigate(PageViewModel page)
    {
        CurrentPage?.OnLeaving();
        CurrentPage = page;
        Announcer.Say(page.EntryAnnouncement);
    }

    [RelayCommand]
    private void Help()
    {
        if (CurrentPage is not null) Announcer.Say(CurrentPage.HelpText);
    }

    public void Dispose()
    {
        CurrentPage?.OnLeaving();
        Narration.Dispose();
        Announcer.Dispose();
    }
}

/// <summary>Базовый класс экрана: справка, сообщение пользователю, доступ к оболочке.</summary>
public abstract partial class PageViewModel : ObservableObject
{
    protected PageViewModel(ShellViewModel shell) => Shell = shell;

    protected ShellViewModel Shell { get; }

    /// <summary>Что произносится по F1.</summary>
    public abstract string HelpText { get; }

    /// <summary>Что произносится при открытии экрана.</summary>
    public virtual string EntryAnnouncement => "";

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _isError;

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

    public override string HelpText => "Заставка. Нажмите любую клавишу, чтобы продолжить.";
    public override string EntryAnnouncement => "СлайдВойс. Озвучивание презентаций.";

    public void Complete() => Shell.ShowAuth(animate: true);
}
