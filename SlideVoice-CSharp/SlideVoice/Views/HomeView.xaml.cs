using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SlideVoice.ViewModels;

namespace SlideVoice.Views;

public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
        Loaded += (_, _) => OpenButton.Focus();

        // Выбранный слайд всегда виден в списке, даже если его выбрала программа во время чтения
        SlideList.SelectionChanged += (_, _) =>
        {
            if (SlideList.SelectedItem is { } item) SlideList.ScrollIntoView(item);
        };

        // Page Up / Page Down перехватываем раньше списка, чтобы они всегда листали слайды
        PreviewKeyDown += (_, e) =>
        {
            if (DataContext is not HomeViewModel vm) return;
            if (e.Key == Key.Next) { vm.NextCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.Prior) { vm.PreviousCommand.Execute(null); e.Handled = true; }
        };

        SlideList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && DataContext is HomeViewModel vm)
            {
                vm.PlaySlideCommand.Execute(null);
                e.Handled = true;
            }
        };
    }
}
