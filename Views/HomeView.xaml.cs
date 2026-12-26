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
        Loaded += (_, _) => { UpdateLayoutMode(); OpenButton.Focus(); };

        // Раскладка подстраивается под ширину окна и масштаб интерфейса (до 200 %)
        SizeChanged += (_, _) => UpdateLayoutMode();
        Scroller.SizeChanged += (_, _) => UpdatePageHeight();
        Header.SizeChanged += (_, _) => UpdatePageHeight();
        PlayerButtons.SizeChanged += (_, _) => UpdatePageHeight();
        StatusCard.SizeChanged += (_, _) => UpdatePageHeight();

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

    /// <summary>Узкая раскладка: окно маленькое или интерфейс увеличен (ширина считается до масштабирования).</summary>
    private const double NarrowWidth = 900;

    private bool? _narrow;

    /// <summary>
    /// В узком окне кнопки профиля уходят под заголовок, а список слайдов — над текстом слайда.
    /// Так при увеличении до 200 % ничего не обрезается и не нужна прокрутка вбок
    /// (ГОСТ Р 52872-2019, п. 1.4.4, 1.4.10).
    /// </summary>
    private void UpdateLayoutMode()
    {
        var narrow = ActualWidth < NarrowWidth;
        if (narrow == _narrow) return;
        _narrow = narrow;

        DockPanel.SetDock(HeaderButtons, narrow ? Dock.Bottom : Dock.Right);
        HeaderButtons.Margin = narrow ? new Thickness(0, 12, 0, 0) : new Thickness(24, 0, 0, 0);
        DockPanel.SetDock(KeysHint, narrow ? Dock.Bottom : Dock.Right);
        KeysHint.Margin = narrow ? new Thickness(0, 6, 0, 0) : new Thickness(16, 0, 0, 0);

        var star = new GridLength(1, GridUnitType.Star);
        var zero = new GridLength(0);
        var gap = new GridLength(16);
        ListColumn.Width = star;
        GapColumn.Width = narrow ? zero : gap;
        TextColumn.Width = narrow ? zero : new GridLength(2, GridUnitType.Star);
        ListRow.Height = star;
        GapRow.Height = narrow ? gap : zero;
        TextRow.Height = narrow ? new GridLength(1.4, GridUnitType.Star) : zero;
        Grid.SetColumn(SlideTextBox, narrow ? 0 : 2);
        Grid.SetRow(SlideTextBox, narrow ? 2 : 0);
        UpdatePageHeight();
    }

    /// <summary>
    /// Страница занимает всё окно, а если элементам не хватает места — становится выше
    /// и прокручивается. Список слайдов при этом прокручивается сам, а не растягивает страницу.
    /// </summary>
    private void UpdatePageHeight()
    {
        if (!IsLoaded) return;
        var cardChrome = Math.Max(0, SlideCard.ActualHeight - SlideArea.ActualHeight);
        var slideAreaMin = _narrow == true ? 320 : 140;
        var needed = Header.ActualHeight + Header.Margin.Bottom
                     + cardChrome + slideAreaMin + SlideCard.Margin.Bottom
                     + PlayerButtons.ActualHeight + PlayerButtons.Margin.Bottom
                     + StatusCard.ActualHeight + 40;   // 40 — поля страницы сверху и снизу
        var height = Math.Max(Scroller.ViewportHeight, Math.Max(640, needed));
        if (Math.Abs(PageRoot.Height - height) > 0.5) PageRoot.Height = height;
    }
}
