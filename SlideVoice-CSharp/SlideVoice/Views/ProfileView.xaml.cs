using System.Windows;
using System.Windows.Controls;
using SlideVoice.ViewModels;

namespace SlideVoice.Views;

public partial class ProfileView : UserControl
{
    public ProfileView()
    {
        InitializeComponent();
        Loaded += (_, _) => NameBox.Focus();
        CurrentField.Submitted += (_, _) => NewField.FocusInput();
        NewField.Submitted += (_, _) => RepeatField.FocusInput();
        RepeatField.Submitted += (_, _) => ChangePassword();
    }

    private void ChangePassword_Click(object sender, RoutedEventArgs e) => ChangePassword();

    private void ChangePassword()
    {
        if (DataContext is not ProfileViewModel vm) return;
        var changed = vm.ChangePassword(CurrentField.Password, NewField.Password, RepeatField.Password);
        if (!changed) return;
        CurrentField.Clear();
        NewField.Clear();
        RepeatField.Clear();
    }
}
