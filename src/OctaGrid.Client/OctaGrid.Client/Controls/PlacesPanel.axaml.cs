using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Controls.Dialogs;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Controls;

/// <summary>The Places view of the dashboard.</summary>
public partial class PlacesPanel : UserControl
{
    private PlacePositionViewModel? _focused;
    private NavigationMethod _focusMethod;
    private PlacesViewModel? _viewModel;

    public PlacesPanel()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, OnPreviewPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(Button.ClickEvent, OnClick);
        UnplacedList.AddHandler(GotFocusEvent, OnUnplacedGotFocus);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _viewModel?.Unplaced.CollectionChanged -= OnUnplacedChanged;
        _viewModel = DataContext as PlacesViewModel;
        _viewModel?.Unplaced.CollectionChanged += OnUnplacedChanged;
    }

    // Not a KeyBinding: those run before the key event, so an Esc still held from closing a dialog would act here too.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _viewModel is { } viewModel)
        {
            FocusPosition(viewModel.Picked ?? viewModel.OpenPosition);
            viewModel.BackCommand.Execute(null);
            e.Handled = true;
        }
    }

    // The second click of a double click would take the first one back, or place the printer that slid under the pointer
    // when the one before it left the list.
    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e) =>
        e.Handled = _viewModel is { IsArranging: true }
            && e.ClickCount > 1
            && (e.Source as Visual)?.FindAncestorOfType<PlacePositionTile>(includeSelf: true) is not null;

    // A key that is still held would take the click back, or act on the printer that gets the focus after it.
    private void OnClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { IsArranging: true }
            && (e.Source as Visual)?.FindAncestorOfType<PlacePositionTile>(includeSelf: true) is not null
            && TopLevel.GetTopLevel(this) is { } window)
        {
            OverlayDialog.IgnoreHeldKeys(window);
        }
    }

    private void OnUnplacedGotFocus(object? sender, FocusChangedEventArgs e)
    {
        _focused = (e.Source as Visual)?.FindAncestorOfType<PlacePositionTile>(includeSelf: true)?.DataContext as PlacePositionViewModel;
        _focusMethod = e.NavigationMethod;
    }

    // A printer that leaves the list takes the focus with it.
    private void OnUnplacedChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_viewModel is not { } viewModel
            || _focused is not { } focused
            || e.OldItems?.Contains(focused) != true
            || TopLevel.GetTopLevel(this) is not { } window)
        {
            return;
        }

        var index = e.OldStartingIndex;
        var printer = focused.Tile;
        Dispatcher.UIThread.Post(
            () =>
            {
                if (window.FocusManager?.GetFocusedElement() is not null)
                {
                    return;
                }

                var unplaced = viewModel.Unplaced;
                var target = unplaced.Contains(focused) ? focused
                    : unplaced.Count > 0 ? unplaced[Math.Min(index, unplaced.Count - 1)]
                    : viewModel.AllPositions().FirstOrDefault(p => p.Tile == printer);
                TileOf(target)?.FocusButtonInPlace(_focusMethod);
            },
            DispatcherPriority.Input);
    }

    private PlacePositionTile? TileOf(PlacePositionViewModel? position) => position is null
        ? null
        : this.GetVisualDescendants().OfType<PlacePositionTile>().FirstOrDefault(t => t.DataContext == position);

    private void FocusPosition(PlacePositionViewModel? position) => TileOf(position)?.FocusButton();
}
