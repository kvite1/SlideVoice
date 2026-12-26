using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SlideVoice.ViewModels;

public sealed partial class AuthViewModel : PageViewModel
{
    public AuthViewModel(ShellViewModel shell, bool register, bool animate) : base(shell)
    {
        _isRegisterMode = register;
        AnimateEntrance = animate;
    }

    /// <summary>Карточка выезжает снизу (только сразу после заставки).</summary>
    public bool AnimateEntrance { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(Subheading), nameof(SubmitText), nameof(SwitchText),
                              nameof(SubmitHelp), nameof(SwitchHelp), nameof(SubmitGlyph), nameof(SwitchGlyph),
                              nameof(CanGoBack), nameof(ShowRememberMe))]
    private bool _isRegisterMode;

    [ObservableProperty]
    private string _login = "";

    /// <summary>Запомнить вход: при следующем запуске программа откроется сразу на главном экране.</summary>
    [ObservableProperty]
    private bool _rememberMe = true;

    public bool ShowRememberMe => !IsRegisterMode;

    [ObservableProperty]
    private string _displayName = "";

    public string Heading => IsRegisterMode ? "Регистрация" : "Вход в SlideVoice";
    public string Subheading => IsRegisterMode ? "Заполните поля и нажмите «Создать профиль»" : "Введите логин и пароль";
    public string SubmitText => IsRegisterMode ? "СОЗДАТЬ ПРОФИЛЬ" : "ВОЙТИ";
    public string SwitchText => IsRegisterMode ? "Уже есть профиль? Войти" : "Нет профиля? Создать";
    /// <summary>Значки кнопок: «войти» — замок, «создать профиль» — человек с плюсом, «назад ко входу» — стрелка.</summary>
    public string SubmitGlyph => IsRegisterMode ? "\uE8FA" : "\uE785";
    public string SwitchGlyph => IsRegisterMode ? "\uE72B" : "\uE8FA";
    public string SubmitHelp => IsRegisterMode ? "Создаёт новый профиль с введёнными данными" : "Входит в программу с введёнными логином и паролем";
    public string SwitchHelp => IsRegisterMode ? "Возвращает к экрану входа" : "Открывает регистрацию нового профиля";

    public override string Title => Heading;

    public override string HelpText => IsRegisterMode
        ? "Регистрация. Заполните имя и логин и дважды введите пароль, " +
          "затем нажмите Создать профиль. Пароль — не короче восьми символов, с буквами и цифрами. " +
          "Переход между полями — клавиша Tab."
        : "Вход. Введите логин и пароль и нажмите Войти. Если профиля нет, нажмите Создать. " +
          "Переход между полями — клавиша Tab.";

    public override string EntryAnnouncement =>
        (IsRegisterMode ? "Регистрация." : "Вход в СлайдВойс.") + " Для справки нажмите F1.";

    /// <summary>Из регистрации можно вернуться ко входу.</summary>
    public override bool CanGoBack => IsRegisterMode;

    public override void GoBack() => SwitchMode();

    [RelayCommand]
    private void SwitchMode()
    {
        IsRegisterMode = !IsRegisterMode;
        Message = null;
        Shell.Announcer.Say(EntryAnnouncement);
    }

    /// <summary>Пароли передаются из окна напрямую: PasswordBox намеренно не поддерживает привязку.</summary>
    public bool Submit(string password, string repeat)
    {
        if (IsRegisterMode)
        {
            var result = Shell.Accounts.Register(DisplayName, Login, password, repeat);
            if (!result.Success)
            {
                Notify(result.Error!, error: true);
                return false;
            }
            IsRegisterMode = false;
            Notify("Профиль создан. Теперь введите пароль, чтобы войти.");
            return true;
        }

        var account = Shell.Accounts.Authenticate(Login, password);
        if (account is null)
        {
            Notify("Неверный логин или пароль. Попробуйте ещё раз.", error: true);
            return false;
        }
        Shell.SignIn(account, RememberMe);
        return true;
    }
}
