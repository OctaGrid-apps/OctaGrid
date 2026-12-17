using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Views;

/// <summary>
/// The printer page. Its code-behind picks files to upload and drags printer actions in edit mode; where an action goes
/// is decided by <see cref="PrinterActionsViewModel"/>.
/// </summary>
[ViewFor(typeof(PrinterPageViewModel))]
public partial class PrinterPageView : UserControl
{
    // A press becomes a drag once the pointer has moved this far.
    private const double DragThreshold = 6;

    private const string ActionClass = "action-item";
    private const string DraggingClass = "dragging";
    private const string DropBeforeClass = "drop-before";
    private const string DropAfterClass = "drop-after";

    private static readonly DataFormat<PrinterActionItemViewModel> ActionFormat =
        DataFormat.CreateInProcessFormat<PrinterActionItemViewModel>("octagrid-printer-action");

    private Control? _marked;
    private PointerPressedEventArgs? _press;
    private Control? _pressed;
    private Point _pressedAt;

    public PrinterPageView()
    {
        InitializeComponent();

        var groups = this.FindControl<ItemsControl>("ActionGroups")!;
        DragDrop.AddDragOverHandler(groups, OnActionDragOver);
        DragDrop.AddDragLeaveHandler(groups, (_, _) => Mark(null, false));
        DragDrop.AddDropHandler(groups, OnActionDrop);

        // Handled events too: in edit mode an action's own button takes no clicks, but its parts may still handle the press.
        groups.AddHandler(PointerPressedEvent, OnActionPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        groups.AddHandler(PointerMovedEvent, OnActionMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        groups.AddHandler(PointerReleasedEvent, (_, _) => ForgetPress(), RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private async void UploadFileButton_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PrinterPageViewModel page)
        {
            await FileUploadPicker.PickAndUploadAsync(this, page.Files);
        }
    }

    private PrinterActionsViewModel? Actions => (DataContext as PrinterPageViewModel)?.PrinterActions;

    // The action under the pointer, by its badge.
    private static (Control? Badge, PrinterActionItemViewModel? Item) ActionAt(object? source)
    {
        foreach (var visual in (source as Visual)?.GetSelfAndVisualAncestors() ?? [])
        {
            if (visual is Control control && control.Classes.Contains(ActionClass) && control.DataContext is PrinterActionItemViewModel item)
            {
                return (control, item);
            }
        }

        return (null, null);
    }

    private void OnActionPressed(object? sender, PointerPressedEventArgs e)
    {
        ForgetPress();
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || ActionAt(e.Source) is not ({ } badge, { IsEditing: true }))
        {
            return;
        }

        _press = e;
        _pressed = badge;
        _pressedAt = e.GetPosition(this);
    }

    // async void: an event handler. Nothing may escape, or the app ends.
    private async void OnActionMoved(object? sender, PointerEventArgs e)
    {
        if (_press is not { } press || _pressed is not { DataContext: PrinterActionItemViewModel item } badge)
        {
            return;
        }

        var distance = e.GetPosition(this) - _pressedAt;
        if (Math.Abs(distance.X) < DragThreshold && Math.Abs(distance.Y) < DragThreshold)
        {
            return;
        }

        ForgetPress();
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(ActionFormat, item));
        badge.Classes.Add(DraggingClass);
        try
        {
            await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move);
        }
        finally
        {
            badge.Classes.Remove(DraggingClass);
            Mark(null, false);
        }
    }

    // The drop the pointer is over: before or after the action under it, by which half of it the pointer is on.
    private static PrinterActionDrop? DropAt(DragEventArgs e, out Control? badge)
    {
        (badge, var target) = ActionAt(e.Source);
        if (badge is null || target is null || e.DataTransfer.TryGetValue(ActionFormat) is not { } dragged)
        {
            return null;
        }

        var after = e.GetPosition(badge).X > badge.Bounds.Width / 2;
        return new PrinterActionDrop(dragged, target, after);
    }

    private void OnActionDragOver(object? sender, DragEventArgs e)
    {
        var drop = DropAt(e, out var badge);
        var accepted = drop is not null && Actions?.CanDrop(drop) == true;
        e.DragEffects = accepted ? DragDropEffects.Move : DragDropEffects.None;
        Mark(accepted ? badge : null, drop?.After == true);
        e.Handled = true;
    }

    // async void: an event handler. Nothing may escape, or the app ends.
    private async void OnActionDrop(object? sender, DragEventArgs e)
    {
        var drop = DropAt(e, out _);
        Mark(null, false);
        e.Handled = true;
        if (drop is not null && Actions is { } actions && actions.CanDrop(drop))
        {
            // The command reports its own failures.
            await actions.DropActionCommand.ExecuteAsync(drop);
        }
    }

    private void Mark(Control? badge, bool after)
    {
        _marked?.Classes.Remove(DropBeforeClass);
        _marked?.Classes.Remove(DropAfterClass);
        _marked = badge;
        _marked?.Classes.Add(after ? DropAfterClass : DropBeforeClass);
    }

    private void ForgetPress()
    {
        _press = null;
        _pressed = null;
    }
}
