using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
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
        ConfigureAccessibility();

        var speech = new SpeechService();
        var announcer = new Announcer(speech);
        FocusAnnouncer.Register(announcer);
        _shell = new ShellViewModel(new AccountService(), speech, new NarrationService(speech), announcer);

        MainWindow = new MainWindow { DataContext = _shell };
        MainWindow.Show();
    }

    /// <summary>
    /// Общие настройки доступности (ГОСТ Р 52872-2019):
    /// язык интерфейса — русский, чтобы диктор читал текст русским голосом (п. 3.1.1);
    /// всплывающие подсказки не исчезают сами, пока пользователь их не закроет (п. 1.4.13).
    /// </summary>
    private static void ConfigureAccessibility()
    {
        var russian = new CultureInfo("ru-RU");
        CultureInfo.DefaultThreadCurrentCulture = russian;
        CultureInfo.DefaultThreadCurrentUICulture = russian;
        Thread.CurrentThread.CurrentCulture = russian;
        Thread.CurrentThread.CurrentUICulture = russian;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(russian.IetfLanguageTag)));

        ToolTipService.ShowDurationProperty.OverrideMetadata(typeof(DependencyObject),
            new FrameworkPropertyMetadata(int.MaxValue));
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
