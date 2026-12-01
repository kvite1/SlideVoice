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
/// приложения сразу (обработчики классов WPF). Название элемента берётся из
/// AutomationProperties.Name — того же свойства, которое читают экранные дикторы.
/// </summary>
public static class FocusAnnouncer
{
    private static Announcer? _announcer;
    private static readonly DispatcherTimer SliderTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private static Slider? _pendingSlider;

    public static void Register(Announcer announcer)
    {
        _announcer = announcer;
        EventManager.RegisterClassHandler(typeof(UIElement), UIElement.GotKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler(OnGotFocus));
        EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.MouseEnterEvent,
            new MouseEventHandler(OnMouseEnter));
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
        var text = Describe(element);
        if (!string.IsNullOrWhiteSpace(text)) _announcer?.Hint(text);
    }

    private static void OnMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is ButtonBase { IsEnabled: true } button && button.Focusable)
            _announcer?.Hint(Describe(button) ?? "");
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

    /// <summary>Текст, который произносится для элемента.</summary>
    public static string? Describe(DependencyObject element)
    {
        var name = NameOf(element);
        return element switch
        {
            PasswordBox => $"Поле пароля. {name}",
            TextBox { IsReadOnly: true } tb => $"{name}. {tb.Text}",
            TextBox tb => $"Поле ввода. {name}" + (tb.Text.Length > 0 ? $". Введено: {tb.Text}" : ". Пусто"),
            Slider s => $"Ползунок. {name}. Сейчас {FormatValue(s)}. Меняйте стрелками влево и вправо.",
            CheckBox cb => $"Переключатель. {name}. {(cb.IsChecked == true ? "Включено" : "Выключено")}. Пробел — изменить.",
            ComboBox c => $"Выпадающий список. {name}. Выбрано: {c.SelectedItem}. Alt и стрелка вниз — открыть.",
            ComboBoxItem item => item.Content?.ToString(),
            ListBoxItem item => item.Content?.ToString(),
            ListBox => $"Список. {name}",
            ButtonBase => $"Кнопка. {name}",
            _ => name.Length > 0 ? name : null,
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
