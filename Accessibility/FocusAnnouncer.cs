using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using SlideVoice.Services;

namespace SlideVoice.Accessibility;

/// <summary>
/// Озвучивает элемент, на который перешёл фокус или навели мышь, — для всего
/// приложения сразу (обработчики классов WPF). Произносится название элемента
/// (AutomationProperties.Name) и его назначение (AutomationProperties.HelpText) —
/// те же свойства читают экранные дикторы NVDA, JAWS и «Экранный диктор».
/// </summary>
public static class FocusAnnouncer
{
    private static Announcer? _announcer;
    private static readonly DispatcherTimer SliderTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private static Slider? _pendingSlider;
    private static DependencyObject? _lastHovered;

    public static void Register(Announcer announcer)
    {
        _announcer = announcer;
        EventManager.RegisterClassHandler(typeof(UIElement), UIElement.GotKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler(OnGotFocus));
        EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.MouseEnterEvent,
            new MouseEventHandler(OnMouseEnter));
        EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.MouseLeaveEvent,
            new MouseEventHandler((sender, _) =>
            {
                if (ReferenceEquals(sender, _lastHovered)) _lastHovered = null;
            }));
        EventManager.RegisterClassHandler(typeof(Slider), RangeBase.ValueChangedEvent,
            new RoutedPropertyChangedEventHandler<double>(OnSliderChanged));
        EventManager.RegisterClassHandler(typeof(CheckBox), ToggleButton.CheckedEvent, new RoutedEventHandler(OnToggled));
        EventManager.RegisterClassHandler(typeof(CheckBox), ToggleButton.UncheckedEvent, new RoutedEventHandler(OnToggled));
        EventManager.RegisterClassHandler(typeof(ComboBox), Selector.SelectionChangedEvent,
            new SelectionChangedEventHandler(OnComboChanged));

        SliderTimer.Tick += (_, _) =>
        {
            SliderTimer.Stop();
            if (_pendingSlider is { } s) _announcer?.Hint(FormatValue(s));
        };
    }

    private static void OnGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, e.NewFocus) || sender is not DependencyObject element) return;
        // Фокус пришёл от щелчка мышью по тому же элементу — он уже озвучен при наведении
        if (ReferenceEquals(element, _lastHovered) && Mouse.LeftButton == MouseButtonState.Pressed) return;
        if (_announcer is { OnFocus: false }) return;
        Speak(element);
    }

    private static void OnMouseEnter(object sender, MouseEventArgs e)
    {
        if (_announcer is not { OnHover: true }) return;
        if (sender is not ButtonBase { IsEnabled: true, Focusable: true } button) return;
        if (ReferenceEquals(button, _lastHovered)) return;
        _lastHovered = button;
        Speak(button);
    }

    private static void Speak(DependencyObject element)
    {
        var text = Describe(element, _announcer?.ExplainPurpose ?? true);
        if (!string.IsNullOrWhiteSpace(text)) _announcer?.Hint(text);
    }

    private static void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (sender is not Slider slider) return;
        // Озвучиваем только изменения от пользователя, а не установку значения при открытии экрана
        if (!slider.IsKeyboardFocusWithin && Mouse.LeftButton != MouseButtonState.Pressed) return;
        _pendingSlider = slider;
        SliderTimer.Stop();
        SliderTimer.Start();
    }

    private static void OnToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox cb || !(cb.IsKeyboardFocusWithin || cb.IsMouseOver)) return;
        _announcer?.Hint($"{NameOf(cb)}: {(cb.IsChecked == true ? "включено" : "выключено")}");
    }

    private static void OnComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { IsKeyboardFocusWithin: true } combo && !combo.IsDropDownOpen)
            _announcer?.Hint($"Выбрано: {combo.SelectedItem}");
    }

    /// <summary>
    /// Текст подсказки: название, затем назначение и текущее состояние.
    /// Слова «кнопка», «поле» не произносятся — вместо них звучит, что элемент делает.
    /// </summary>
    public static string? Describe(DependencyObject element, bool explainPurpose = true)
    {
        var name = NameOf(element);
        var purpose = explainPurpose ? AutomationProperties.GetHelpText(element) : "";
        string Join(params string?[] parts) =>
            string.Join(". ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim().TrimEnd('.')));

        return element switch
        {
            PasswordBox => Join(name, purpose),
            TextBox { IsReadOnly: true } tb => Join(name, tb.Text),
            TextBox tb => Join(name, purpose, tb.Text.Length > 0 ? $"Введено: {tb.Text}" : "Пусто"),
            Slider s => Join(name, $"Сейчас {FormatValue(s)}", purpose, "Меняется стрелками влево и вправо"),
            CheckBox cb => Join(name, cb.IsChecked == true ? "Включено" : "Выключено", purpose, "Пробел — переключить"),
            ComboBox c => Join(name, $"Выбрано: {c.SelectedItem}", purpose, "Alt и стрелка вниз — открыть список"),
            ComboBoxItem item => item.Content?.ToString(),
            ListBoxItem item => item.Content?.ToString(),
            ListBox => Join(name, purpose),
            ButtonBase => Join(name, purpose),
            _ => name.Length > 0 ? Join(name, purpose) : null,
        };
    }

    private static string NameOf(DependencyObject element)
    {
        var name = AutomationProperties.GetName(element);
        if (!string.IsNullOrWhiteSpace(name)) return name;
        return element is ContentControl { Content: string text } ? text : "";
    }

    private static string FormatValue(Slider s)
    {
        var format = s.TickFrequency >= 1 ? "0" : "0.0";
        var value = s.Value.ToString(format, CultureInfo.GetCultureInfo("ru-RU"));
        return $"{value} {s.Tag}".Trim();
    }
}
