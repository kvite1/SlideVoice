using System.Windows;
using System.Windows.Threading;
using SlideVoice.Accessibility;
using SlideVoice.Services;
using SlideVoice.ViewModels;

namespace SlideVoice;

public partial class App : Application
{
    private ShellViewModel? _shell;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        var speech = new SpeechService();
        var announcer = new Announcer(speech);
        FocusAnnouncer.Register(announcer);
        _shell = new ShellViewModel(new AccountService(), speech, new NarrationService(speech), announcer);

        MainWindow = new MainWindow { DataContext = _shell };
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shell?.Dispose();
        base.OnExit(e);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Программа не должна закрываться молча — показываем и озвучиваем причину
        _shell?.Announcer.Say("Произошла ошибка. " + e.Exception.Message);
        MessageBox.Show(e.Exception.Message, "SlideVoice — ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
