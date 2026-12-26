using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SlideVoice.Accessibility;
using SlideVoice.ViewModels;

namespace SlideVoice.Views;

/// <summary>
/// Заставка: название печатается по буквам, затем уменьшается и улетает
/// в левый верхний угол — туда, где оно стоит на экране входа.
/// </summary>
public partial class SplashView : UserControl
{
    private const string AppName = "SlideVoice";
    private const double FinalFontSize = 32;      // размер логотипа на экране входа
    private static readonly Point FinalPosition = new(34, 26);

    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(85) };
    private int _letters;
    private bool _finished;

    public SplashView()
    {
        InitializeComponent();
        _typing.Tick += (_, _) => TypeNextLetter();
        Loaded += (_, _) =>
        {
            Keyboard.Focus(this);
            if (Motion.IsOn) _typing.Start();
            else ShowStill();
        };
        PreviewKeyDown += (_, e) => { e.Handled = true; Finish(); };
        PreviewMouseDown += (_, _) => Finish();
    }

    private void TypeNextLetter()
    {
        _letters++;
        Logo.Text = AppName[.._letters];
        if (_letters < AppName.Length) return;

        _typing.Stop();
        Subtitle.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(400)));
        var pause = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        pause.Tick += (_, _) => { pause.Stop(); FlyToCorner(); };
        pause.Start();
    }

    /// <summary>
    /// Анимация выключена: название и подпись показываются сразу и без движения,
    /// через полторы секунды — экран входа (любая клавиша — сразу).
    /// </summary>
    private void ShowStill()
    {
        Logo.Text = AppName;
        Subtitle.Opacity = 1;
        var pause = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        pause.Tick += (_, _) => { pause.Stop(); Finish(); };
        pause.Start();
    }

    private void FlyToCorner()
    {
        if (_finished) return;
        var start = Logo.TranslatePoint(new Point(0, 0), Stage);
        var duration = TimeSpan.FromMilliseconds(650);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var scale = FinalFontSize / Logo.FontSize;

        DoubleAnimation To(double value) => new(value, duration) { EasingFunction = ease };

        Subtitle.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)));
        LogoScale.BeginAnimation(ScaleTransform.ScaleXProperty, To(scale));
        LogoScale.BeginAnimation(ScaleTransform.ScaleYProperty, To(scale));
        LogoMove.BeginAnimation(TranslateTransform.XProperty, To(FinalPosition.X - start.X));
        var moveY = To(FinalPosition.Y - start.Y);
        moveY.Completed += (_, _) => Finish();
        LogoMove.BeginAnimation(TranslateTransform.YProperty, moveY);
    }

    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        _typing.Stop();
        (DataContext as SplashViewModel)?.Complete();
    }
}
