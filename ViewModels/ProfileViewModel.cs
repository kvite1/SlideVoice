using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using SlideVoice.Models;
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
        History = new ObservableCollection<HistoryEntry>(user.History);
        _selectedEntry = History.FirstOrDefault();
    }

    /// <summary>Какие презентации и когда озвучивались — новые сверху.</summary>
    public ObservableCollection<HistoryEntry> History { get; }

    public bool HasHistory => History.Count > 0;
    public bool IsHistoryEmpty => History.Count == 0;

    [ObservableProperty]
    private HistoryEntry? _selectedEntry;

    /// <summary>Открыть выбранную в истории презентацию на главном экране.</summary>
    [RelayCommand]
    private void OpenAgain()
    {
        if (SelectedEntry is null)
        {
            Notify("Сначала выберите запись в истории.", error: true);
            return;
        }
        Shell.ShowHome(openPath: SelectedEntry.FilePath);
    }

    [RelayCommand]
    private void ClearHistory()
    {
        // Удаление нельзя отменить — сначала спрашиваем (ГОСТ Р 52872-2019, п. 3.3.4)
        if (!Shell.Confirm($"Удалить все записи истории ({History.Count})? Отменить это будет нельзя."))
        {
            Notify("История не изменилась.");
            return;
        }
        Shell.Accounts.ClearHistory(Shell.CurrentUser!);
        History.Clear();
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(IsHistoryEmpty));
        Notify("История очищена.");
    }

    [ObservableProperty] private string _displayName;
    [ObservableProperty] private string _login;
    [ObservableProperty] private string _email;

    public string MemberSince { get; }

    public override string Title => "Мой профиль";

    public override string HelpText =>
        "Профиль. В первой карточке — история: какие презентации и когда озвучивались. " +
        "Стрелками выберите запись, Enter или кнопка Открыть снова — открыть презентацию. " +
        "Ниже можно изменить имя, логин и почту, а также сменить пароль. " +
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
