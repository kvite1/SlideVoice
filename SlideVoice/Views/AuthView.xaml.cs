using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SlideVoice.Accessibility;
using SlideVoice.ViewModels;

namespace SlideVoice.Views;

public partial class AuthView : UserControl
{
    public AuthView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        PasswordField.Submitted += (_, _) =>
        {
            if (Model?.IsRegisterMode == true) RepeatField.FocusInput();
            else Submit();
        };
        RepeatField.Submitted += (_, _) => Submit();
        LoginBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            PasswordField.FocusInput();
        };
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is INotifyPropertyChanged oldVm) oldVm.PropertyChanged -= OnModelChanged;
            if (e.NewValue is INotifyPropertyChanged newVm) newVm.PropertyChanged += OnModelChanged;
        };
    }

    private AuthViewModel? Model => DataContext as AuthViewModel;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        FocusFirstField();
        // Анимация выключена в настройках или в Windows — карточка появляется сразу
        if (Model?.AnimateEntrance != true || !Motion.IsOn) return;

        // Карточка плавно выезжает снизу и проявляется
        var duration = TimeSpan.FromMilliseconds(550);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        CardMove.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(160, 0, duration) { EasingFunction = ease });
        CardBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AuthViewModel.IsRegisterMode)) return;
        PasswordField.Clear();
        RepeatField.Clear();
        Dispatcher.BeginInvoke(new Action(FocusFirstField), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void FocusFirstField()
    {
        if (Model?.IsRegisterMode == true) NameBox.Focus();
        else if (string.IsNullOrEmpty(LoginBox.Text)) LoginBox.Focus();
        else PasswordField.FocusInput();
    }

    private void Submit_Click(object sender, RoutedEventArgs e) => Submit();

    private void Submit()
    {
        if (Model is not { } vm) return;
        var ok = vm.Submit(PasswordField.Password, RepeatField.Password);
        if (!ok)
        {
            PasswordField.Clear();
            RepeatField.Clear();
            if (!vm.IsRegisterMode) PasswordField.FocusInput();
        }
    }
}
