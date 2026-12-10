using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Controls;

/// <summary>
/// The statistics and the list of prints, with their filters. It reads the next page as its host's scroll viewer
/// nears its end; whoever hosts it (the History page, the printer page) decides when the view model loads.
/// </summary>
public partial class PrintHistoryPanel : UserControl
{
    // How close to the end of the list, in pixels, the next page is read.
    private const double LoadMoreDistance = 400;

    private ScrollViewer? _scroller;

    public PrintHistoryPanel()
    {
        InitializeComponent();
        AddHandler(GotFocusEvent, OnSearchFocused, handledEventsToo: true);
        AddHandler(LostFocusEvent, OnSearchLeft, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnSearchClicked, handledEventsToo: true);
        foreach (var box in this.GetLogicalDescendants().OfType<AutoCompleteBox>().Where(IsSearch))
        {
            box.ItemFilter = (search, item) => Matches(box, search, item);
        }
    }

    // A click on a closed search opens it, as on a drop-down. A click while it is open lands on its list's dismiss
    // layer, which closes it, so clicking again toggles it.
    private static void OnSearchClicked(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left && Search(e.Source) is { } box && !box.IsDropDownOpen)
        {
            box.IsDropDownOpen = true;
        }
    }

    // The text of the chosen item lists every item, so a search that has chosen one opens like a drop-down.
    private static bool Matches(AutoCompleteBox box, string? search, object? item) =>
        string.IsNullOrEmpty(search)
        || (box.SelectedItem is { } chosen && search == chosen.ToString())
        || item?.ToString()?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true;

    // An empty search lists every printer or material as soon as it is entered, as a drop-down would.
    private static void OnSearchFocused(object? sender, FocusChangedEventArgs e)
    {
        if (Search(e.Source) is { } box && string.IsNullOrEmpty(box.Text) && !box.IsDropDownOpen)
        {
            box.IsDropDownOpen = true;
        }
    }

    // Text that chose nothing is cleared when the search is left, so it does not read as a filter.
    private static void OnSearchLeft(object? sender, RoutedEventArgs e)
    {
        if (Search(e.Source) is { } box && box.SelectedItem is null && !box.IsDropDownOpen && !box.IsKeyboardFocusWithin)
        {
            box.Text = string.Empty;
        }
    }

    private static AutoCompleteBox? Search(object? source) =>
        source is Visual visual && visual.FindAncestorOfType<AutoCompleteBox>(includeSelf: true) is { } box && IsSearch(box)
            ? box
            : null;

    private static bool IsSearch(AutoCompleteBox box) => box.Classes.Contains("history-search");

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scroller = this.FindAncestorOfType<ScrollViewer>();
        if (_scroller is not null)
        {
            _scroller.ScrollChanged += OnScrollChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_scroller is not null)
        {
            _scroller.ScrollChanged -= OnScrollChanged;
            _scroller = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    // The "Show more prints" button below the list does the same from the keyboard.
    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is ScrollViewer scroller
            && IsEffectivelyVisible
            && DataContext is PrintHistoryViewModel history
            && scroller.Offset.Y + scroller.Viewport.Height >= scroller.Extent.Height - LoadMoreDistance
            && history.LoadMoreCommand.CanExecute(null))
        {
            history.LoadMoreCommand.Execute(null);
        }
    }
}
