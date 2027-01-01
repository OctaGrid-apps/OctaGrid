using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Controls;

/// <summary>
/// The card of the printer that is open in the Places view, drawn over the page beside the printer's tile, so that opening
/// and closing it moves nothing. A layer in the page and not a popup: a dialog the card opens must come on top of it.
/// </summary>
public partial class PrinterPeek : UserControl
{
    private ContentPage? _page;
    private bool _pressedCard;
    private PlacePositionTile? _tile;
    private Rect _tileBounds;
    private PlacesViewModel? _viewModel;

    public PrinterPeek()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _viewModel?.PropertyChanged -= OnViewModelChanged;
        _viewModel = DataContext as PlacesViewModel;
        _viewModel?.PropertyChanged += OnViewModelChanged;
        Show();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _page = this.FindAncestorOfType<ContentPage>();
        _page?.AddHandler(PointerPressedEvent, OnPagePressed, RoutingStrategies.Tunnel);
        LayoutUpdated += OnLayoutUpdated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _page?.RemoveHandler(PointerPressedEvent, OnPagePressed);
        _page = null;
        LayoutUpdated -= OnLayoutUpdated;
        _viewModel?.CloseCardCommand.Execute(null);
    }

    // The card was placed for the size before.
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _viewModel?.CloseCardCommand.Execute(null);
    }

    // Not a KeyBinding: those run before the key event, so an Esc still held from closing a dialog would act here too.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            _viewModel?.CloseCardCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Where the card goes: beside the tile, else below or above it, so that it does not cover what was clicked. Where
    /// none of these has room, on the side with more of it.
    /// </summary>
    internal static Point Place(Rect tile, Size card, Size area, double gap)
    {
        var x = Math.Clamp(tile.X, 0, Math.Max(0, area.Width - card.Width));
        var y = Math.Clamp(tile.Y, 0, Math.Max(0, area.Height - card.Height));
        if (tile.Right + gap + card.Width <= area.Width)
        {
            return new Point(tile.Right + gap, y);
        }

        if (tile.X - gap - card.Width >= 0)
        {
            return new Point(tile.X - gap - card.Width, y);
        }

        if (tile.Bottom + gap + card.Height <= area.Height)
        {
            return new Point(x, tile.Bottom + gap);
        }

        if (tile.Y - gap - card.Height >= 0)
        {
            return new Point(x, tile.Y - gap - card.Height);
        }

        return new Point(tile.X > area.Width - tile.Right ? 0 : Math.Max(0, area.Width - card.Width), y);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlacesViewModel.OpenPosition))
        {
            Show();
        }
        else if (e.PropertyName == nameof(PlacesViewModel.OpenCard) && _tile is not null
            && (Surface.IsKeyboardFocusWithin || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null))
        {
            // The button that had the focus goes away with the card before, and Esc needs it in here.
            Surface.Focus();
        }
    }

    private void Show()
    {
        var hadFocus = Surface.IsKeyboardFocusWithin;
        var before = _tile;
        _tile = _viewModel?.OpenPosition is { } position
            ? _page?.GetVisualDescendants().OfType<PlacePositionTile>().FirstOrDefault(t => t.DataContext == position)
            : null;
        Surface.IsVisible = _tile is not null;
        if (_tile is null)
        {
            if (hadFocus)
            {
                before?.FocusButtonInPlace();
            }

            return;
        }

        _tileBounds = BoundsOf(_tile);
        Surface.MaxHeight = Bounds.Height;
        Surface.Margin = default;
        Surface.Measure(Bounds.Size);
        var at = Place(_tileBounds, Surface.DesiredSize, Bounds.Size, this.TryFindResource("Gap.Inline", out var gap) ? (double)gap! : 0);
        Surface.Margin = new Thickness(at.X, at.Y, 0, 0);

        // On the card as a whole: a key that is still held must not press one of its buttons.
        Surface.Focus();
    }

    private Rect BoundsOf(Visual tile) => new(tile.TranslatePoint(default, this) ?? default, tile.Bounds.Size);

    // The card does not follow a tile that is scrolled or moved: a button of the card could come under the pointer.
    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (_tile is not null && BoundsOf(_tile) != _tileBounds)
        {
            _viewModel?.CloseCardCommand.Execute(null);
        }
    }

    private void OnPagePressed(object? sender, PointerPressedEventArgs e)
    {
        var source = e.Source as Visual;
        var wasOnCard = _pressedCard;
        _pressedCard = source is not null && Surface.IsVisualAncestorOf(source);
        if (_pressedCard)
        {
            // The second click of a double click on a tile, where the window leaves no room beside it.
            e.Handled = e.ClickCount > 1 && !wasOnCard;
        }
        else if (source?.FindAncestorOfType<PlacePositionTile>(includeSelf: true) is null)
        {
            _viewModel?.CloseCardCommand.Execute(null);
        }
    }
}
