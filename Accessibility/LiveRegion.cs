using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace SlideVoice.Accessibility;

/// <summary>
/// «Живая область» для экранных дикторов (ГОСТ Р 52872-2019, п. 4.1.3 — сообщения о состоянии).
/// Когда текст элемента меняется, NVDA, JAWS и «Экранный диктор» Windows сами произносят его,
/// хотя фокус остаётся на месте. Пример: <c>a:LiveRegion.Mode="Polite"</c> у строки состояния.
/// Текст, который заканчивается многоточием, считается промежуточным и не произносится.
/// </summary>
public static class LiveRegion
{
    public static readonly DependencyProperty ModeProperty = DependencyProperty.RegisterAttached(
        "Mode", typeof(AutomationLiveSetting), typeof(LiveRegion),
        new PropertyMetadata(AutomationLiveSetting.Off, OnModeChanged));

    public static AutomationLiveSetting GetMode(DependencyObject d) => (AutomationLiveSetting)d.GetValue(ModeProperty);
    public static void SetMode(DependencyObject d, AutomationLiveSetting value) => d.SetValue(ModeProperty, value);

    private static readonly DependencyPropertyDescriptor TextDescriptor =
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));

    private static void OnModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock text) return;
        var mode = (AutomationLiveSetting)e.NewValue;
        AutomationProperties.SetLiveSetting(text, mode);
        text.Loaded -= OnLoaded;
        text.Unloaded -= OnUnloaded;
        TextDescriptor.RemoveValueChanged(text, OnTextChanged);
        if (mode == AutomationLiveSetting.Off) return;

        // Подписка только пока элемент на экране — иначе экраны, с которых ушли, остались бы в памяти
        text.Loaded += OnLoaded;
        text.Unloaded += OnUnloaded;
        if (text.IsLoaded) TextDescriptor.AddValueChanged(text, OnTextChanged);
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        TextDescriptor.RemoveValueChanged(sender, OnTextChanged);
        TextDescriptor.AddValueChanged(sender, OnTextChanged);
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e) =>
        TextDescriptor.RemoveValueChanged(sender, OnTextChanged);

    private static void OnTextChanged(object? sender, EventArgs e)
    {
        if (sender is not TextBlock text || string.IsNullOrWhiteSpace(text.Text)) return;
        // Промежуточное состояние («Читаю слайд 3 из 10…», «Записываю…») не произносится:
        // оно меняется каждые несколько секунд и мешало бы слушать саму презентацию.
        // Диктор сообщает только итог: «Презентация озвучена полностью», «Сохранено», ошибки.
        if (text.Text.TrimEnd().EndsWith('…')) return;
        // Событие поднимается после обновления разметки: к этому моменту элемент,
        // скрытый до появления сообщения, уже показан. Невидимый текст не произносится.
        text.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!text.IsVisible) return;
            var peer = UIElementAutomationPeer.FromElement(text) ?? UIElementAutomationPeer.CreatePeerForElement(text);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }), System.Windows.Threading.DispatcherPriority.Background);
    }
}
