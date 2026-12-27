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
        MaterialSearch.GotFocus += OnMaterialSearchFocused;
        MaterialSearch.PropertyChanged += OnMaterialSearchChanged;
        MaterialSearch.AddHandler(PointerPressedEvent, OnMaterialSearchPressed, RoutingStrategies.Tunnel);
        MaterialSearch.AddHandler(KeyDownEvent, OnMaterialSearchKeyDown, RoutingStrategies.Tunnel);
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

    // An empty search never gets to open, so entering it is what first reads the materials.
    private async void OnMaterialSearchFocused(object? sender, FocusChangedEventArgs e) => await LoadMaterialsAsync();

    // The materials listed can be out of date by the time the search is opened again. Typing also opens the list, and
    // DropDownOpening is raised for each letter: neither may repeat a read that fails.
    private async void OnMaterialSearchChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == AutoCompleteBox.IsDropDownOpenProperty
            && e.GetNewValue<bool>()
            && string.IsNullOrEmpty(MaterialSearch.Text)
            && DataContext is PrintHistoryViewModel { MaterialChoices.Count: > 0 })
        {
            await LoadMaterialsAsync();
        }
    }

    // An empty search that kept the focus, as after a failed read, gets neither event above. A press that brings the
    // focus is seen here before it does, so it does not read twice.
    private async void OnMaterialSearchPressed(object? sender, PointerPressedEventArgs e)
    {
        if (MaterialSearch.IsKeyboardFocusWithin)
        {
            await LoadMissingMaterialsAsync();
        }
    }

    private async void OnMaterialSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Down or Key.F4)
        {
            await LoadMissingMaterialsAsync();
        }
    }

    // After a failed read what is searched for can be missing from the materials listed. An empty search that has
    // materials reads them as it opens.
    private Task LoadMissingMaterialsAsync() =>
        DataContext is PrintHistoryViewModel history
        && (history.MaterialChoices.Count == 0
            || (history.HasStatisticsError && !MaterialSearch.IsDropDownOpen && !string.IsNullOrEmpty(MaterialSearch.Text)))
            ? LoadMaterialsAsync()
            : Task.CompletedTask;

    private async Task LoadMaterialsAsync()
    {
        if (DataContext is not PrintHistoryViewModel history)
        {
            return;
        }

        var wasEmpty = history.MaterialChoices.Count == 0;
        await history.LoadMaterialsCommand.ExecuteAsync(null);
        if (wasEmpty && history.MaterialChoices.Count > 0 && MaterialSearch.IsKeyboardFocusWithin)
        {
            MaterialSearch.IsDropDownOpen = true;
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
        _scroller?.ScrollChanged += OnScrollChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _scroller?.ScrollChanged -= OnScrollChanged;
        _scroller = null;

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
