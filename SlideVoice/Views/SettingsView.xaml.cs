using System.Windows.Controls;

namespace SlideVoice.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => FirstSlider.Focus();
    }
}
