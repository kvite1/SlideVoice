using System.Windows;

namespace SlideVoice.Controls;

/// <summary>
/// Значок кнопки: символ из шрифта значков Windows (Segoe Fluent Icons / Segoe MDL2 Assets).
/// Задаётся в XAML как c:ButtonIcon.Glyph="&amp;#xE713;", шаблон кнопки рисует его слева от текста.
/// Значки — это шрифт, поэтому они чёткие при любом масштабе и меняют цвет вместе с кнопкой.
/// </summary>
public static class ButtonIcon
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.RegisterAttached(
        "Glyph", typeof(string), typeof(ButtonIcon), new FrameworkPropertyMetadata(""));

    public static string GetGlyph(DependencyObject element) => (string)element.GetValue(GlyphProperty);

    public static void SetGlyph(DependencyObject element, string value) => element.SetValue(GlyphProperty, value);
}
