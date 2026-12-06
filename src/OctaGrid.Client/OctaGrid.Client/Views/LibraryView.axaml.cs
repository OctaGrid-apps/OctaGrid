using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Views;

/// <summary>
/// The file pickers and drag and drop of the Library page: they need the window. What is added or moved is decided by
/// <see cref="LibraryViewModel"/>.
/// </summary>
[ViewFor(typeof(LibraryViewModel))]
public partial class LibraryView : ContentPage
{
    // A press becomes a drag once the pointer has moved this far, so a click stays a click.
    private const double DragThreshold = 6;

    private const string DropTargetClass = "drop-target";

    private static readonly DataFormat<object> RowFormat = DataFormat.CreateInProcessFormat<object>("octagrid-library-row");

    private Control? _dropTarget;
    private PointerPressedEventArgs? _press;
    private object? _pressedRow;
    private Point _pressedAt;

    public LibraryView()
    {
        InitializeComponent();

        // The owner of the page supplies its view model (see NavigationRailItem.PageDataContext).
        Loaded += async (_, _) =>
        {
            RestartProgressBars();

            if (DataContext is LibraryViewModel viewModel)
            {
                await viewModel.LoadDataCommand.ExecuteAsync(null);
            }
        };

        var dropArea = this.FindControl<Border>("DropArea")!;
        DragDrop.AddDragOverHandler(dropArea, OnDragOver);
        DragDrop.AddDragLeaveHandler(dropArea, (_, _) => Highlight(null));
        DragDrop.AddDropHandler(dropArea, OnDrop);

        // Handled events too: a folder row is a button, which handles the press.
        AddHandler(PointerPressedEvent, OnRowPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnRowMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => ForgetPress(), RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    // async void: an event handler. Nothing may escape, or the app ends.
    private async void AddFilesButton_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LibraryViewModel library || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        var picked = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add files to the library",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("G-code and 3MF") { Patterns = LibraryUploadReader.Patterns }],
        });
        if (picked.Count > 0)
        {
            await AddAsync(library, picked, folderId: null);
        }
    }

    private async void Download_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LibraryViewModel library
            || (sender as StyledElement)?.DataContext is not LibraryFileRowViewModel row
            || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        var target = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Download",
            SuggestedFileName = row.Name,
            ShowOverwritePrompt = true,
        });
        if (target is not null)
        {
            await library.SaveCopyCommand.ExecuteAsync(new LibrarySaveRequest(row, target.OpenWriteAsync));
        }
    }

    // An indeterminate bar that was shown while the page was away stays frozen when the page comes back; turning the
    // animation off and on again starts it.
    private void RestartProgressBars()
    {
        foreach (var name in new[] { "AddProgress", "SendProgress" })
        {
            if (this.FindControl<ProgressBar>(name) is { } bar)
            {
                // Deliberately set twice: assigning true to a bar that is already true does not restart it.
                bar.IsIndeterminate = false;
                bar.IsIndeterminate = true;
            }
        }
    }

    private static async Task AddAsync(LibraryViewModel library, IReadOnlyList<IStorageItem> items, Guid? folderId)
    {
        LibraryAddRequest request;
        try
        {
            request = await LibraryUploadReader.ReadAsync(items, folderId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be listed: add what can be named, which is nothing, and say so.
            request = new LibraryAddRequest([new LibraryUpload(items[0].Name, () => Task.FromException<Stream>(ex))], folderId);
        }

        await library.AddAsync(request);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var row = e.DataTransfer.TryGetValue(RowFormat);
        var (control, folderId) = FolderAt(e.Source);

        if (row is not null)
        {
            // A row can only be dropped on a folder other than itself.
            var accepted = folderId is not null && !(row is LibraryFolderRowViewModel folder && folder.Folder.Id == folderId);
            e.DragEffects = accepted ? DragDropEffects.Move : DragDropEffects.None;
            Highlight(accepted ? control : null);
        }
        else if (e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.Copy;
            Highlight(control ?? this.FindControl<Border>("DropArea"));
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
            Highlight(null);
        }

        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        Highlight(null);
        e.Handled = true;
        if (DataContext is not LibraryViewModel library)
        {
            return;
        }

        var (_, folderId) = FolderAt(e.Source);
        if (e.DataTransfer.TryGetValue(RowFormat) is { } row)
        {
            if (folderId is { } destination)
            {
                await library.MoveCommand.ExecuteAsync(new LibraryMoveRequest(row, destination));
            }
        }
        else if (e.DataTransfer.TryGetFiles() is { Length: > 0 } items)
        {
            // Taken before the first await: the drag's data does not outlive the handler.
            await AddAsync(library, items, folderId);
        }
    }

    // The folder row or path step under the pointer.
    private static (Control? Control, Guid? FolderId) FolderAt(object? source)
    {
        foreach (var visual in (source as Visual)?.GetSelfAndVisualAncestors() ?? [])
        {
            if (visual is Button button && button.Classes.Contains("library-folder")
                && button.DataContext is LibraryFolderRowViewModel folder)
            {
                return (button, folder.Folder.Id);
            }

            if (visual is Button step && step.Classes.Contains("library-crumb") && step.DataContext is LibraryCrumb crumb)
            {
                return (step, crumb.FolderId);
            }
        }

        return (null, null);
    }

    private void Highlight(Control? control)
    {
        if (ReferenceEquals(control, _dropTarget))
        {
            return;
        }

        _dropTarget?.Classes.Remove(DropTargetClass);
        _dropTarget = control;
        _dropTarget?.Classes.Add(DropTargetClass);
    }

    private void OnRowPressed(object? sender, PointerPressedEventArgs e)
    {
        ForgetPress();
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        foreach (var visual in (e.Source as Visual)?.GetSelfAndVisualAncestors() ?? [])
        {
            // The row's own buttons are not handles to drag it by; a folder row itself is.
            if (visual is Button button && !button.Classes.Contains("library-folder"))
            {
                return;
            }

            if (visual is Control control
                && (control.Classes.Contains("library-folder") || control.Classes.Contains("library-file")))
            {
                _press = e;
                _pressedRow = control.DataContext;
                _pressedAt = e.GetPosition(this);
                return;
            }
        }
    }

    private async void OnRowMoved(object? sender, PointerEventArgs e)
    {
        if (_press is not { } press || _pressedRow is not { } row)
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
        data.Add(DataTransferItem.Create(RowFormat, row));
        await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move);
        Highlight(null);
    }

    private void ForgetPress()
    {
        _press = null;
        _pressedRow = null;
    }
}
