using System.Windows;

namespace SlideVoice;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        StateChanged += (_, _) => UpdateFrame();
        Loaded += (_, _) => UpdateFrame();
    }

    /// <summary>
    /// Окно без системной рамки при разворачивании выходит за край экрана
    /// на ширину невидимой рамки — компенсируем отступом.
    /// </summary>
    private void UpdateFrame()
    {
        var maximized = WindowState == WindowState.Maximized;
        WindowFrame.Margin = maximized ? new Thickness(7) : new Thickness(0);
        MaximizeButton.Content = maximized ? "❐" : "□";
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
