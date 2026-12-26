using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace SlideVoice.Controls;

public partial class PasswordInput : UserControl
{
    public static readonly DependencyProperty IsRevealedProperty = DependencyProperty.Register(
        nameof(IsRevealed), typeof(bool), typeof(PasswordInput),
        new PropertyMetadata(false, (d, _) => ((PasswordInput)d).UpdateMode()));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(PasswordInput),
        new PropertyMetadata("", (d, e) => ((PasswordInput)d).ApplyLabel((string)e.NewValue)));

    public event EventHandler? Submitted;

    private bool _syncing;

    public PasswordInput()
    {
        InitializeComponent();
        Hidden.KeyDown += OnKeyDown;
        Shown.KeyDown += OnKeyDown;
    }

    /// <summary>Показывать ли символы пароля.</summary>
    public bool IsRevealed
    {
        get => (bool)GetValue(IsRevealedProperty);
        set => SetValue(IsRevealedProperty, value);
    }

    /// <summary>Название поля для экранного диктора и голосовых подсказок.</summary>
    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string Password => Hidden.Password;

    public void Clear()
    {
        Hidden.Clear();
        Shown.Clear();
    }

    public void FocusInput() => (IsRevealed ? (Control)Shown : Hidden).Focus();

    private void ApplyLabel(string label)
    {
        AutomationProperties.SetName(Hidden, label);
        AutomationProperties.SetName(Shown, label + ". Пароль показан");
        AutomationProperties.SetIsRequiredForForm(Hidden, true);
        AutomationProperties.SetIsRequiredForForm(Shown, true);
    }

    private void UpdateMode()
    {
        var hadFocus = IsKeyboardFocusWithin;
        Shown.Visibility = IsRevealed ? Visibility.Visible : Visibility.Collapsed;
        Hidden.Visibility = IsRevealed ? Visibility.Collapsed : Visibility.Visible;
        if (hadFocus) FocusInput();
    }

    private void Hidden_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _syncing = true;
        Shown.Text = Hidden.Password;
        _syncing = false;
    }

    private void Shown_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing) return;
        _syncing = true;
        Hidden.Password = Shown.Text;
        _syncing = false;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Submitted?.Invoke(this, EventArgs.Empty);
    }
}
