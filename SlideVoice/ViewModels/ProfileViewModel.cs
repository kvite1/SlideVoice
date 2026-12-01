using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SlideVoice.ViewModels;

public sealed partial class ProfileViewModel : PageViewModel
{
    public ProfileViewModel(ShellViewModel shell) : base(shell)
    {
        var user = shell.CurrentUser!;
        _displayName = user.DisplayName;
        _login = user.Login;
        _email = user.Email;
        MemberSince = $"Профиль создан {user.CreatedAt:d MMMM yyyy}";
    }

    [ObservableProperty] private string _displayName;
    [ObservableProperty] private string _login;
    [ObservableProperty] private string _email;

    public string MemberSince { get; }

    public override string HelpText =>
        "Профиль. В первой карточке можно изменить имя, логин и почту и нажать Сохранить данные. " +
        "Во второй — смена пароля: введите текущий пароль и дважды новый, затем нажмите Сменить пароль. " +
        "Escape или кнопка Назад слева вверху — вернуться на главный экран.";

    public override bool CanGoBack => true;

    public override void GoBack() => Shell.ShowHome();

    public override string EntryAnnouncement => "Профиль. Для справки нажмите F1.";

    [RelayCommand]
    private void SaveProfile()
    {
        var result = Shell.Accounts.UpdateProfile(Shell.CurrentUser!, DisplayName, Login, Email);
        Notify(result, "Данные профиля сохранены.");
    }

    /// <summary>Возвращает true, если пароль изменён (окно тогда очищает поля).</summary>
    public bool ChangePassword(string current, string next, string repeat)
    {
        var result = Shell.Accounts.ChangePassword(Shell.CurrentUser!, current, next, repeat);
        Notify(result, "Пароль изменён.");
        return result.Success;
    }
}
