using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Controls.Dialogs;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Controls;

/// <summary>
/// Covers the top of the dashboard while printers are arranged, so that nobody takes the page for the one where a click
/// opens a printer.
/// </summary>
public partial class ArrangeBar : UserControl
{
    private ContentPage? _page;
    private PlacesViewModel? _viewModel;

    public ArrangeBar()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _viewModel?.PropertyChanged -= OnViewModelChanged;
        _viewModel = DataContext as PlacesViewModel;
        _viewModel?.PropertyChanged += OnViewModelChanged;
    }

    // A pointer that only moves does not count: a nudged mouse is nobody who arranges.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _page = this.FindAncestorOfType<ContentPage>();
        _page?.AddHandler(PointerPressedEvent, OnPageUsed, RoutingStrategies.Tunnel);
        _page?.AddHandler(PointerWheelChangedEvent, OnPageUsed, RoutingStrategies.Tunnel);
        _page?.AddHandler(KeyDownEvent, OnPageUsed, RoutingStrategies.Tunnel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _page?.RemoveHandler(PointerPressedEvent, OnPageUsed);
        _page?.RemoveHandler(PointerWheelChangedEvent, OnPageUsed);
        _page?.RemoveHandler(KeyDownEvent, OnPageUsed);
        _page = null;
    }

    // Not a KeyBinding: those run before the key event, so an Esc still held from closing a dialog would act here too.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _viewModel is { } viewModel)
        {
            FocusMarked();
            viewModel.BackCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnPageUsed(object? sender, RoutedEventArgs e) => _viewModel?.KeepArranging();

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlacesViewModel.IsArranging))
        {
            IgnoreHeldKeys();

            // What had the focus is hidden or disabled only after this, and a menu that closes returns it there first.
            Dispatcher.UIThread.Post(MoveFocus, DispatcherPriority.Input);
        }
        else if ((e.PropertyName == nameof(PlacesViewModel.CanUndo) && _viewModel is { CanUndo: false, IsArranging: true })
            || (e.PropertyName == nameof(PlacesViewModel.Next) && _viewModel is { Next: null, IsArranging: true }))
        {
            // A button that is hidden now may have had it.
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (TopLevel.GetTopLevel(this)?.FocusManager is { } focus && focus.GetFocusedElement() is null)
                    {
                        Surface.Focus();
                    }
                },
                DispatcherPriority.Input);
        }
    }

    private void IgnoreHeldKeys()
    {
        if (TopLevel.GetTopLevel(this) is { } window)
        {
            OverlayDialog.IgnoreHeldKeys(window);
        }
    }

    private void MoveFocus()
    {
        if (_viewModel is null || _page is null)
        {
            return;
        }

        if (_viewModel.IsArranging)
        {
            Surface.Focus();
        }
        else if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Visual { IsEffectivelyVisible: true })
        {
            _page.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "PlacesMenuButton")?.Focus();
        }
    }

    // These buttons hide themselves, which would lose the focus. Click is raised before the command runs.
    private void OnMoveButtonClick(object? sender, RoutedEventArgs e)
    {
        IgnoreHeldKeys();
        FocusMarked();
    }

    private void FocusMarked()
    {
        if ((_viewModel?.Picked ?? _viewModel?.Next) is { } marked)
        {
            _page?.GetVisualDescendants().OfType<PlacePositionTile>().FirstOrDefault(t => t.DataContext == marked)?.FocusButtonInPlace();
        }
    }
}
