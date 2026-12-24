using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Library;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// The Library page: the folders and files of the open folder, or of the whole library while searching. The library is
/// read whole, and read again after every change.
/// </summary>
public partial class LibraryViewModel : ViewModelBase, IDialogParticipant
{
    private const string Unexpected = "Something went wrong. The details are in the log.";

    private readonly ApplicationState _appState;
    private readonly ChangeReload _changeReload;
    private readonly IByteArrayImageCache _images;
    private readonly ILibraryClient _client;
    private readonly ConnectorCatalog? _connectors;
    private readonly IPrinterCommandsClient? _printerCommands;
    private readonly IPrintersClient? _printers;
    private readonly ILogger<LibraryViewModel> _logger;
    private readonly INotificationService _notifications;

    private Guid _currentFolderId;
    private LibraryResponse? _library;
    private int _loads;
    private CancellationTokenSource? _thumbnails;
    private Guid? _workspaceId;

    public LibraryViewModel(
        ILibraryClient client,
        ApplicationState appState,
        IByteArrayImageCache images,
        INotificationService notifications,
        ILogger<LibraryViewModel>? logger = null,
        IPrintersClient? printers = null,
        IPrinterCommandsClient? printerCommands = null,
        ConnectorCatalog? connectors = null,
        TimeProvider? time = null)
    {
        _client = client;
        _printers = printers;
        _printerCommands = printerCommands;
        _connectors = connectors;
        _appState = appState;
        _images = images;
        _notifications = notifications;
        _logger = logger ?? NullLogger<LibraryViewModel>.Instance;
        _changeReload = new ChangeReload(() => ReloadAsync(CancellationToken.None), time ?? TimeProvider.System);
        WeakReferenceMessenger.Default.Register<LibraryEntityChanged>(this, HandleLibraryChanged);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial IReadOnlyList<LibraryFolderRowViewModel> Folders { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial IReadOnlyList<LibraryFileRowViewModel> Files { get; private set; } = [];

    /// <summary>The path to the open folder, from the library's top folder.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<LibraryCrumb> Breadcrumbs { get; private set; } = [];

    /// <summary>Part of a name to look for in the whole library; empty shows the open folder.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyTitle), nameof(EmptyMessage))]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(IsEmpty))]
    public partial string? ErrorMessage { get; private set; }

    public bool HasError => ErrorMessage is not null;

    /// <summary>The library was read and there is nothing to show.</summary>
    public bool IsEmpty => _library is not null && !IsLoading && !HasError && Folders.Count == 0 && Files.Count == 0;

    public string EmptyTitle => SearchText.Length > 0 ? "Nothing found" : "No files here";

    public string EmptyMessage => SearchText.Length > 0
        ? "No file or folder has a name like this."
        : "Add G-code or 3MF files, or drop them here.";

    [ObservableProperty]
    public partial string TotalSizeText { get; private set; } = string.Empty;

    /// <summary>Which file is being added; null while none is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAdding))]
    public partial string? AddStatus { get; private set; }

    public bool IsAdding => AddStatus is not null;

    /// <summary>What could not be added the last time, and why.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAddProblems))]
    public partial IReadOnlyList<string> AddProblems { get; private set; } = [];

    public bool HasAddProblems => AddProblems.Count > 0;

    /// <summary>The file being sent to a printer and where; null while none is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSending))]
    public partial string? SendStatus { get; private set; }

    public bool IsSending => SendStatus is not null;

    partial void OnSearchTextChanged(string value) => ShowContent();

    [RelayCommand]
    private Task LoadData(CancellationToken cancellationToken) => ReloadAsync(cancellationToken);

    [RelayCommand]
    private void OpenFolder(LibraryFolderRowViewModel folder) => Open(folder.Folder.Id);

    [RelayCommand]
    private void GoToFolder(LibraryCrumb crumb) => Open(crumb.FolderId);

    [RelayCommand]
    private void DismissProblems() => AddProblems = [];

    /// <summary>Adds what was picked or dropped, unless files are still being added.</summary>
    internal Task AddAsync(LibraryAddRequest request)
    {
        // Refused before the command: ExecuteAsync cancels the running add's token before the method body runs.
        if (IsAdding)
        {
            _notifications.ShowInfo("Still adding files", "Add these when the current files are done.");
            return Task.CompletedTask;
        }

        return AddFilesCommand.ExecuteAsync(request);
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task AddFiles(LibraryAddRequest request, CancellationToken cancellationToken)
    {
        if (_library is not { } library)
        {
            return;
        }

        var target = request.FolderId ?? _currentFolderId;
        var folders = library.Folders
            .Where(f => f.ParentId is not null)
            .ToDictionary(f => (f.ParentId!.Value, f.Name.ToUpperInvariant()), f => f.Id);
        var problems = new List<string>();
        var added = 0;
        AddProblems = [];
        AddStatus = "Adding files…";
        try
        {
            var (title, subject) = request.Files.Count == 1
                ? ("File uploading", request.Files[0].Name)
                : ("Files uploading", $"{request.Files.Count} files");
            await _notifications.RunWithProgressAsync(title, subject, async (progress, token) =>
            {
                for (var i = 0; i < request.Files.Count && !token.IsCancellationRequested; i++)
                {
                    var index = i;
                    var upload = request.Files[i];
                    AddStatus = $"Adding {i + 1} of {request.Files.Count}: {upload.Name}";
                    progress.Report((double)index / request.Files.Count);
                    try
                    {
                        var folderId = await EnsureFoldersAsync(target, upload.Folders, folders, token);
                        await using var content = new ProgressReadStream(
                            await upload.OpenAsync(),
                            share => progress.Report(share is { } done ? (index + done) / request.Files.Count : (double)index / request.Files.Count));
                        await _client.AddFileAsync(folderId, content, upload.Name, token);
                        added++;
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to add a file to library folder {FolderId}", target);
                        problems.Add($"{upload.Name}: {(ex is AppException ? ex.Message : Unexpected)}");
                    }
                }
            }, cancellationToken: cancellationToken);
        }
        finally
        {
            AddStatus = null;
        }

        if (request.Skipped > 0)
        {
            problems.Add($"Files that are not G-code or 3MF were left out: {request.Skipped}.");
        }

        if (request.TooDeep > 0)
        {
            problems.Add($"Folders nested deeper than the library allows were left out: {request.TooDeep}.");
        }

        if (request.Truncated)
        {
            problems.Add("There were more files than can be added at once. Add the rest separately.");
        }

        AddProblems = problems;
        if (added > 0)
        {
            _notifications.ShowSuccess("Library", added == 1 ? "1 file added." : $"{added} files added.");
        }

        // Not the add's token: what was added before a cancel has to be shown.
        await ReloadAsync(CancellationToken.None);
    }

    [RelayCommand]
    private async Task NewFolder(CancellationToken cancellationToken)
    {
        var parent = _currentFolderId;
        if (await this.ShowOverlayDialogAsync("New folder", new TextPromptViewModel("Folder name", "Create")) is { } name)
        {
            await CreateFolderAsync(parent, name, cancellationToken);
        }
    }

    [RelayCommand]
    private async Task RenameFolder(LibraryFolderRowViewModel folder, CancellationToken cancellationToken)
    {
        var prompt = new TextPromptViewModel("Folder name", "Rename", folder.Name);
        if (await this.ShowOverlayDialogAsync("Rename folder", prompt) is { } name)
        {
            await ChangeAsync("Folder not renamed", () => _client.RenameFolderAsync(folder.Folder.Id, name, cancellationToken), cancellationToken);
        }
    }

    [RelayCommand]
    private async Task MoveFolder(LibraryFolderRowViewModel folder, CancellationToken cancellationToken)
    {
        var excluded = Subtree(folder.Folder.Id);
        if (folder.Folder.ParentId is { } parent)
        {
            excluded.Add(parent);
        }

        if (await ChooseFolderAsync($"Move \"{folder.Name}\"", excluded) is { } destination)
        {
            await MoveAsync(new LibraryMoveRequest(folder, destination.FolderId), cancellationToken);
        }
    }

    [RelayCommand]
    private async Task DeleteFolder(LibraryFolderRowViewModel folder, CancellationToken cancellationToken)
    {
        var confirm = new ConfirmViewModel(DeleteFolderQuestion(folder), "Delete");
        if (await this.ShowOverlayDialogAsync("Delete folder", confirm) == true)
        {
            await ChangeAsync("Folder not deleted", () => _client.DeleteFolderAsync(folder.Folder.Id, cancellationToken), cancellationToken);
        }
    }

    [RelayCommand]
    private async Task RenameFile(LibraryFileRowViewModel file, CancellationToken cancellationToken)
    {
        var prompt = new TextPromptViewModel("File name", "Rename", file.Name);
        if (await this.ShowOverlayDialogAsync("Rename file", prompt) is { } name && name != file.Name)
        {
            await RenameFileAsync(file, name, cancellationToken);
        }
    }

    [RelayCommand]
    private async Task MoveFile(LibraryFileRowViewModel file, CancellationToken cancellationToken)
    {
        if (await ChooseFolderAsync($"Move \"{file.Name}\"", [file.File.FolderId]) is { } destination)
        {
            await MoveAsync(new LibraryMoveRequest(file, destination.FolderId), cancellationToken);
        }
    }

    [RelayCommand]
    private async Task DeleteFile(LibraryFileRowViewModel file, CancellationToken cancellationToken)
    {
        var confirm = new ConfirmViewModel($"Delete \"{file.Name}\" from the library? This cannot be undone.", "Delete");
        if (await this.ShowOverlayDialogAsync("Delete file", confirm) == true)
        {
            await ChangeAsync("File not deleted", () => _client.DeleteFileAsync(file.File.Id, cancellationToken), cancellationToken);
        }
    }

    // No token parameter: with one, running the command again would cancel the send in progress. The command is
    // disabled while it runs, so only one send runs at a time.
    [RelayCommand]
    private async Task SendToPrinter(LibraryFileRowViewModel file)
    {
        var cancellationToken = CancellationToken.None;
        if (_appState.SelectedWorkspace is not { } workspace || _printers is null || _connectors is null)
        {
            return;
        }

        try
        {
            var candidates = await PrintersThatTakeAsync(workspace.Id, file.Name, cancellationToken);
            if (candidates.Count == 0)
            {
                _notifications.ShowInfo("No printer for this file", $"None of the printers in this workspace can receive {file.Name}.");
                return;
            }

            if (await this.ShowOverlayDialogAsync($"Send \"{file.Name}\"", new PrinterChoiceViewModel(candidates)) is not { } printer)
            {
                return;
            }

            if (await AlreadyOnPrinterAsync(printer.PrinterId, file.Name, cancellationToken)
                && await this.ShowOverlayDialogAsync(
                    "Replace file",
                    new ConfirmViewModel($"{printer.Name} already has a file named \"{file.Name}\". Replace it?", "Replace")) != true)
            {
                return;
            }

            SendStatus = $"Sending \"{file.Name}\" to {printer.Name}…";
            await _notifications.RunWithProgressAsync(
                "File uploading",
                file.Name,
                (_, token) => _client.SendToPrinterAsync(file.File.Id, printer.PrinterId, token),
                printer.PrinterId,
                cancellationToken);
            _notifications.ShowSuccess("File sent", $"{file.Name} is on {printer.Name}.");
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Sending library file {FileId} to a printer was cancelled", file.File.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send library file {FileId} to a printer", file.File.Id);
            _notifications.ShowError("File not sent", ex is AppException ? ex.Message : Unexpected);
        }
        finally
        {
            SendStatus = null;
        }
    }

    private async Task<IReadOnlyList<LibraryPrinterChoice>> PrintersThatTakeAsync(Guid workspaceId, string fileName, CancellationToken cancellationToken)
    {
        var printers = await _printers!.GetPrintersListAsync(workspaceId, new GetPrintersQuery(null), cancellationToken);
        return printers
            .Select(p => (Printer: p, Connector: _connectors!.Find(p.AgentId, p.ConnectorId)))
            .Where(p => p.Connector?.AcceptsUpload(fileName) == true)
            .Select(p => new LibraryPrinterChoice(p.Printer.Id, p.Printer.Name, p.Connector!.DisplayName))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    // When the printer's files cannot be listed the send goes ahead without the question, as the upload reports its own failure.
    private async Task<bool> AlreadyOnPrinterAsync(Guid printerId, string fileName, CancellationToken cancellationToken)
    {
        if (_printerCommands is null)
        {
            return false;
        }

        try
        {
            var files = await _printerCommands.GetPrinterFilesAsync(printerId, cancellationToken);
            return files.Any(f => string.Equals(f.FileName, fileName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not list the files of printer {PrinterId} before sending a file", printerId);
            return false;
        }
    }

    /// <summary>Moves a file or folder, as the "Move to" dialog and dragging onto a folder both do.</summary>
    // No token parameter: with one, dropping a second item cancels the move of the first.
    [RelayCommand]
    private Task Move(LibraryMoveRequest request) => MoveAsync(request, CancellationToken.None);

    // Several downloads run side by side. No token parameter: with one, ExecuteAsync cancels the previous call's.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SaveCopy(LibrarySaveRequest request)
    {
        var targetOpened = false;
        var saved = false;
        try
        {
            await _notifications.RunWithProgressAsync("File downloading", request.File.Name, async (progress, cancellationToken) =>
            {
                // The source first: when it cannot be read, the user's target file is left alone.
                await using var source = await _client.OpenFileAsync(request.File.File.Id, cancellationToken);
                await using (var target = await request.CreateTargetAsync())
                {
                    targetOpened = true;
                    await source.CopyToAsync(target, progress, cancellationToken);
                }

                saved = true;
            });
            _notifications.ShowSuccess("File downloaded", request.File.Name);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Saving a copy of library file {FileId} was cancelled", request.File.File.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save a copy of library file {FileId}", request.File.File.Id);
            _notifications.ShowError("File not downloaded", ex is AppException ? ex.Message : Unexpected);
        }
        finally
        {
            if (targetOpened && !saved)
            {
                await DiscardTargetAsync(request);
            }
        }
    }

    // Opening the target emptied a file the user chose to replace, so the half that is left is worth no more than nothing.
    private async Task DiscardTargetAsync(LibrarySaveRequest request)
    {
        if (request.DeleteTargetAsync is not { } delete)
        {
            return;
        }

        try
        {
            await delete();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not remove the unfinished copy of library file {FileId}", request.File.File.Id);
        }
    }

    /// <summary>The thumbnails of the files shown have arrived, failed or been stopped.</summary>
    internal Task ThumbnailsLoading { get; private set; } = Task.CompletedTask;

    internal Task CreateFolderAsync(Guid parentId, string name, CancellationToken cancellationToken) =>
        ChangeAsync("Folder not created", () => _client.CreateFolderAsync(parentId, name, cancellationToken), cancellationToken);

    internal Task RenameFileAsync(LibraryFileRowViewModel file, string name, CancellationToken cancellationToken) =>
        ChangeAsync("File not renamed", () => _client.RenameFileAsync(file.File.Id, name, file.File.Version, cancellationToken), cancellationToken);

    internal string DeleteFolderQuestion(LibraryFolderRowViewModel folder)
    {
        var subtree = Subtree(folder.Folder.Id);
        var files = _library?.Files.Count(f => subtree.Contains(f.FolderId)) ?? 0;
        var folders = subtree.Count - 1;
        return files == 0 && folders == 0
            ? $"Delete the empty folder \"{folder.Name}\"?"
            : $"Delete \"{folder.Name}\" with everything in it (files: {files}, folders: {folders})? This cannot be undone.";
    }

    private Task MoveAsync(LibraryMoveRequest request, CancellationToken cancellationToken)
    {
        return request.Item switch
        {
            LibraryFileRowViewModel file when file.File.FolderId != request.FolderId => ChangeAsync(
                                "File not moved",
                                () => _client.MoveFileAsync(file.File.Id, request.FolderId, file.File.Version, cancellationToken),
                                cancellationToken),
            LibraryFolderRowViewModel folder when folder.Folder.Id != request.FolderId && folder.Folder.ParentId != request.FolderId => ChangeAsync(
                                "Folder not moved",
                                () => _client.MoveFolderAsync(folder.Folder.Id, request.FolderId, cancellationToken),
                                cancellationToken),
            _ => Task.CompletedTask,
        };
    }

    // Reports a failure and never rethrows: these run from buttons and drops, where an escaping exception ends the app.
    private async Task ChangeAsync(string failureTitle, Func<Task> change, CancellationToken cancellationToken)
    {
        try
        {
            await change();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Library change failed: {Change}", failureTitle);
            _notifications.ShowError(failureTitle, ex is AppException ? ex.Message : Unexpected);
        }

        // After a failure too: a conflict means what is shown is out of date.
        await ReloadAsync(cancellationToken);
    }

    private Task<LibraryFolderChoice?> ChooseFolderAsync(string title, IEnumerable<Guid> excluded) =>
        this.ShowOverlayDialogAsync(title, new FolderChoiceViewModel(FolderChoices(excluded.ToHashSet())));

    /// <summary>Every folder but the excluded ones, by path.</summary>
    internal IReadOnlyList<LibraryFolderChoice> FolderChoices(IReadOnlySet<Guid> excluded) =>
        _library is not { } library
            ? []
            : library.Folders
                .Where(f => !excluded.Contains(f.Id))
                .Select(f => new LibraryFolderChoice(f.Id, PathOf(f.Id)))
                .OrderBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

    private async Task<Guid> EnsureFoldersAsync(
        Guid parentId, IReadOnlyList<string> names, Dictionary<(Guid, string), Guid> known, CancellationToken cancellationToken)
    {
        foreach (var name in names)
        {
            var key = (parentId, name.Trim().ToUpperInvariant());
            if (!known.TryGetValue(key, out var id))
            {
                id = (await _client.CreateFolderAsync(parentId, name, cancellationToken)).Id;
                known[key] = id;
            }

            parentId = id;
        }

        return parentId;
    }

    private void Open(Guid folderId)
    {
        _currentFolderId = folderId;
        if (SearchText.Length > 0)
        {
            SearchText = string.Empty;
        }
        else
        {
            ShowContent();
        }
    }

    // Only the newest load is shown: a change and the notice of it can ask at the same time.
    private async Task ReloadAsync(CancellationToken cancellationToken)
    {
        if (_appState.SelectedWorkspace is not { } workspace)
        {
            return;
        }

        if (_workspaceId != workspace.Id)
        {
            _workspaceId = workspace.Id;
            _library = null;
            _currentFolderId = Guid.Empty;
            AddProblems = [];
            ShowContent();
        }

        var load = ++_loads;
        IsLoading = _library is null;
        ErrorMessage = null;
        try
        {
            var library = await _client.GetLibraryAsync(workspace.Id, cancellationToken);
            if (load == _loads)
            {
                _library = library;
                ShowContent();
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Loading the library of workspace {WorkspaceId} was cancelled", workspace.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load the library of workspace {WorkspaceId}", workspace.Id);
            if (load == _loads)
            {
                ErrorMessage = ex is AppException ? ex.Message : "The library could not be loaded.";
            }
        }
        finally
        {
            if (load == _loads)
            {
                IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    private void ShowContent()
    {
        _thumbnails?.Cancel();
        _thumbnails = null;
        if (_library is not { } library)
        {
            Folders = [];
            Files = [];
            Breadcrumbs = [];
            TotalSizeText = string.Empty;
            return;
        }

        // The open folder may have been deleted since.
        if (library.Folders.All(f => f.Id != _currentFolderId))
        {
            _currentFolderId = library.RootFolderId;
        }

        var search = SearchText.Trim();
        var searching = search.Length > 0;
        bool Matches(string name) => name.Contains(search, StringComparison.CurrentCultureIgnoreCase);

        Folders = library.Folders
            .Where(f => searching ? f.ParentId is not null && Matches(f.Name) : f.ParentId == _currentFolderId)
            .Select(f => new LibraryFolderRowViewModel(this, f, searching ? PathOf(f.ParentId!.Value) : string.Empty))
            .ToList();
        Files = library.Files
            .Where(f => searching ? Matches(f.Name) : f.FolderId == _currentFolderId)
            .Select(f => new LibraryFileRowViewModel(this, f, searching ? PathOf(f.FolderId) : string.Empty))
            .ToList();
        Breadcrumbs = Ancestors(_currentFolderId)
            .Select(f => new LibraryCrumb(f.Id, NameOf(f), f.Id == _currentFolderId))
            .ToList();
        TotalSizeText = $"{PrintFileText.Size(library.TotalBytes)} used";

        var cancellation = new CancellationTokenSource();
        _thumbnails = cancellation;
        ThumbnailsLoading = LoadThumbnailsAsync(Files, cancellation.Token);
    }

    private async Task LoadThumbnailsAsync(IReadOnlyList<LibraryFileRowViewModel> rows, CancellationToken cancellationToken)
    {
        foreach (var row in rows.Where(r => r.File.HasThumbnail))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            // A file's content never changes under its id.
            var key = $"library/{row.File.Id}";
            try
            {
                if (_images.TryGetBytes(key, out var cached) && cached is not null)
                {
                    row.ThumbnailData = cached;
                }
                else if (await _client.GetThumbnailAsync(row.File.Id, cancellationToken) is { } thumbnail)
                {
                    _images.Add(key, thumbnail.Data);
                    row.ThumbnailData = thumbnail.Data;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to load the thumbnail of library file {FileId}", row.File.Id);
            }
        }
    }

    // From the top folder down to the folder itself.
    private List<LibraryFolderResponse> Ancestors(Guid folderId)
    {
        var byId = _library!.Folders.ToDictionary(f => f.Id);
        var path = new List<LibraryFolderResponse>();
        for (Guid? id = folderId; id is { } current && byId.TryGetValue(current, out var folder); id = folder.ParentId)
        {
            path.Insert(0, folder);
        }

        return path;
    }

    private string PathOf(Guid folderId) => string.Join(" / ", Ancestors(folderId).Select(NameOf));

    private static string NameOf(LibraryFolderResponse folder) => folder.ParentId is null ? "Library" : folder.Name;

    private HashSet<Guid> Subtree(Guid folderId)
    {
        var result = new List<Guid> { folderId };
        for (var i = 0; i < result.Count; i++)
        {
            result.AddRange(_library?.Folders.Where(f => f.ParentId == result[i]).Select(f => f.Id) ?? []);
        }

        return [.. result];
    }

    // While files are being added the page reads the library once, at the end.
    private async void HandleLibraryChanged(object recipient, LibraryEntityChanged message)
    {
        if (!IsAdding && message.Value.WorkspaceId == _workspaceId)
        {
            await _changeReload.RequestAsync();
        }
    }
}
