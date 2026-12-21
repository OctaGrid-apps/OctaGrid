using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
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

    private const double MinDropAreaHeight = 160;

    private const string ActionClass = "action-item";
    private const string DraggingClass = "dragging";
    private const string DropBeforeClass = "drop-before";
    private const string DropAfterClass = "drop-after";

    private static readonly DataFormat<PrinterActionItemViewModel> ActionFormat =
        DataFormat.CreateInProcessFormat<PrinterActionItemViewModel>("octagrid-printer-action");

    private readonly ScrollViewer? _pageScroll;
    private readonly DispatcherTimer _dropZoneHide = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private Control? _marked;
    private PointerPressedEventArgs? _press;
    private Control? _pressed;
    private Point _pressedAt;

    public PrinterPageView()
    {
        InitializeComponent();

        _pageScroll = this.FindControl<ScrollViewer>("PageScroll");
        var filesArea = this.FindControl<Control>("FilesDropArea")!;
        filesArea.LayoutUpdated += (_, _) => FillPageHeight(filesArea);
        DragDrop.AddDragOverHandler(filesArea, OnFileDragOver);
        DragDrop.AddDragLeaveHandler(filesArea, (_, _) => _dropZoneHide.Start());
        DragDrop.AddDropHandler(filesArea, OnFileDrop);

        // A press cannot happen during a drag, so one after it means the drag is over, whatever ended it.
        filesArea.AddHandler(PointerPressedEvent, (_, _) => MarkFileDropZone(false), RoutingStrategies.Tunnel, handledEventsToo: true);

        _dropZoneHide.Tick += (_, _) => MarkFileDropZone(false);

        var groups = this.FindControl<ItemsControl>("ActionGroups")!;
        DragDrop.AddDragOverHandler(groups, OnActionDragOver);
        DragDrop.AddDragLeaveHandler(groups, (_, _) => Mark(null, false));
        DragDrop.AddDropHandler(groups, OnActionDrop);

        // Handled events too: in edit mode an action's own button takes no clicks, but its parts may still handle the press.
        groups.AddHandler(PointerPressedEvent, OnActionPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        groups.AddHandler(PointerMovedEvent, OnActionMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        groups.AddHandler(PointerReleasedEvent, (_, _) => ForgetPress(), RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    // The page scrolls, so its content is as tall as it needs, not as the window. The area that takes the drop is stretched
    // to the bottom of the window so that a file can be dropped anywhere below the toolbar.
    private void FillPageHeight(Control area)
    {
        if (!area.IsEffectivelyVisible
            || _pageScroll is not { Content: Border { Child: Control sections } page } scroll
            || area.TranslatePoint(default, scroll) is not { } top
            || area.TranslatePoint(default, sections) is not { } topInSections)
        {
            return;
        }

        // The page is stretched to the window, so its arranged height and the scroll extent say nothing about how much
        // content follows the area; the desired height of the sections does. What follows the area stays, so the page
        // does not scroll.
        var below = sections.DesiredSize.Height - topInSections.Y - area.Bounds.Height + page.Padding.Bottom;
        var height = Math.Max(MinDropAreaHeight, scroll.Viewport.Height - (top.Y + scroll.Offset.Y) - below);
        if (Math.Abs(area.MinHeight - height) > 0.5)
        {
            area.MinHeight = height;
        }
    }

    // Several files or a folder are refused while dragging, not dropped and ignored: the upload takes one file, as the picker.
    private static bool CanDropFile(PrinterPageViewModel page, DragEventArgs e) =>
        page.Card.Permissions.CanManageFiles
        && !page.Files.IsUploading
        && e.DataTransfer.Contains(DataFormat.File)
        && e.DataTransfer.TryGetFiles() is not ({ Length: not 1 } or [IStorageFolder]);

    private void OnFileDragOver(object? sender, DragEventArgs e)
    {
        var accepted = DataContext is PrinterPageViewModel page && CanDropFile(page, e);
        e.DragEffects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        MarkFileDropZone(accepted);
        e.Handled = true;
    }

    // async void: an event handler. Nothing may escape, or the app ends.
    private async void OnFileDrop(object? sender, DragEventArgs e)
    {
        MarkFileDropZone(false);
        e.Handled = true;
        if (DataContext is not PrinterPageViewModel page || !CanDropFile(page, e))
        {
            return;
        }

        // Taken before the first await: the drag's data does not outlive the handler.
        if (e.DataTransfer.TryGetFiles() is [IStorageFile file])
        {
            await FileUploadPicker.UploadAsync(file, page.Files);
        }
    }

    // A leave is followed at once by another drag over the tab when the pointer only moves on to another control, as when
    // the drop area appears under it: hiding straight away would make the area blink. It hides when no drag over follows.
    private void MarkFileDropZone(bool on)
    {
        _dropZoneHide.Stop();
        this.FindControl<Panel>("FilesDropZone")?.Classes.Set("drop-target", on);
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
