using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SlideVoice.ViewModels;

namespace SlideVoice;

public partial class MainWindow : Window
{
    private bool _appActive = true;

    public MainWindow()
    {
        InitializeComponent();
        FitToScreen();
        StateChanged += (_, _) => { UpdateFrame(); UpdateActivity(); };
        Loaded += (_, _) => UpdateFrame();

        // Свернули окно или перешли в другую программу — подсказки замолкают.
        // Используем события приложения, а не окна: собственные диалоги (выбор файла) не считаются уходом.
        if (Application.Current is { } app)
        {
            app.Activated += (_, _) => UpdateActivity(true);
            app.Deactivated += (_, _) => UpdateActivity(false);
        }

        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is INotifyPropertyChanged old) old.PropertyChanged -= OnShellChanged;
            if (e.NewValue is INotifyPropertyChanged now) now.PropertyChanged += OnShellChanged;
            UpdateHintsIcon();
        };
    }

    private ShellViewModel? Shell => DataContext as ShellViewModel;

    private void UpdateActivity(bool? appActive = null)
    {
        if (appActive is { } active) _appActive = active;
        Shell?.SetWindowActive(_appActive && WindowState != WindowState.Minimized);
    }

    /// <summary>Одиночное нажатие Ctrl обрывает текущую подсказку (как в экранных дикторах).</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.LeftCtrl or Key.RightCtrl && !e.IsRepeat) Shell?.SilenceHints();
        base.OnPreviewKeyDown(e);
    }

    /// <summary>Окно открывается не на весь экран, но не больше рабочей области монитора.</summary>
    private void FitToScreen()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width * 0.92);
        Height = Math.Min(Height, area.Height * 0.92);
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.HintsEnabled)) UpdateHintsIcon();
    }

    /// <summary>Значок динамика: со звуком — подсказки включены, перечёркнутый — выключены.</summary>
    private void UpdateHintsIcon() => HintsIcon.Text = Shell?.HintsEnabled == true ? "\uE767" : "\uE74F";

    /// <summary>
    /// Окно без системной рамки при разворачивании выходит за край экрана
    /// на ширину невидимой рамки — компенсируем отступом.
    /// </summary>
    private void UpdateFrame()
    {
        var maximized = WindowState == WindowState.Maximized;
        WindowFrame.Margin = maximized ? new Thickness(7) : new Thickness(0);
        // Развёрнуто — два квадрата («восстановить»), иначе один квадрат
        MaximizeIcon.Data = Geometry.Parse(maximized
            ? "M3.2,0.8 H11.2 V8.8 M0.8,3.2 H8.8 V11.2 H0.8 Z"
            : "M0.8,0.8 H11.2 V11.2 H0.8 Z");
        MaximizeButton.ToolTip = maximized ? "Восстановить" : "Развернуть";
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
