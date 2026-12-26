using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

public partial class FilePickerViewModel : ViewModelBase, IDialogParticipant<PrintMetadata>, IDismissibleDialog
{
    // Matches the agent's limit of three FTPS connections per printer.
    private const int ThumbnailConcurrency = 3;

    private readonly IPrinterCommandsClient _printerCommands;
    // Files whose details are asked for at once: about a screenful, and few enough to come back quickly.
    private const int DetailsBatchSize = 8;

    private CancellationTokenSource? _thumbnails;

    // The files whose details and thumbnail were asked for, so a fill resumed after a pause starts after them.
    private readonly HashSet<PrintMetadataListItem> _filled = [];
    private bool _fillPaused;
    private readonly Guid _printerId;
    private readonly IByteArrayImageCache _imageCache;
    private readonly ILogger<FilePickerViewModel> _logger;
    private readonly INotificationService? _notifications;
    private readonly IAppSettingsStore? _settings;

    /// <param name="settings">Where the chosen order is kept, so every file list opens in it. Without it, newest first.</param>
    /// <param name="notifications">Where the outcome of an upload is reported.</param>
    public FilePickerViewModel(
        Guid printerId,
        IPrinterCommandsClient printerCommands,
        IByteArrayImageCache imageCache,
        ILogger<FilePickerViewModel>? logger = null,
        WorkspacePermissions? permissions = null,
        IAppSettingsStore? settings = null,
        INotificationService? notifications = null)
    {
        _printerCommands = printerCommands;
        _imageCache = imageCache;
        _logger = logger ?? NullLogger<FilePickerViewModel>.Instance;
        _notifications = notifications;
        _printerId = printerId;
        AskToOverwrite = ShowOverwriteQuestionAsync;
        Permissions = permissions ?? WorkspacePermissions.Unrestricted;
        SelectedSort = FileSortOption.Of(settings?.ClientSettings.FileSortOrder);

        // Set after the saved order is applied, so opening a list does not write it back.
        _settings = settings;

        // An upload started from a page that was left is still running: show it, and show the files once it ends.
        if (notifications?.FindProgress(printerId) is { } running)
        {
            Follow(running);
        }
    }

    private UploadFollower? _follower;

    private void Follow(ToastContent running)
    {
        UploadingFileName = running.Message;
        _follower = new UploadFollower(this, running);
    }

    /// <summary>
    /// Stops waiting for an upload that was already running when this list was opened. Called when the list is left, so
    /// it does not reload after nobody is looking at it.
    /// </summary>
    public void StopFollowingUpload()
    {
        _follower?.Detach();
        _follower = null;
    }

    private void OnFollowedUploadFinished()
    {
        _follower = null;
        UploadingFileName = null;
        if (LoadDataCommand.CanExecute(null))
        {
            _ = LoadDataCommand.ExecuteAsync(null).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    // The upload's toast outlives every list that is opened while it runs, so it holds the list weakly: one that is left
    // without calling StopFollowingUpload is not kept alive by it.
    private sealed class UploadFollower
    {
        private readonly WeakReference<FilePickerViewModel> _picker;

        private readonly ToastContent _running;

        public UploadFollower(FilePickerViewModel picker, ToastContent running)
        {
            _picker = new WeakReference<FilePickerViewModel>(picker);
            _running = running;
            running.PropertyChanged += OnRunningChanged;
        }

        public void Detach() => _running.PropertyChanged -= OnRunningChanged;

        private void OnRunningChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(ToastContent.IsFinished) || !_running.IsFinished)
            {
                return;
            }

            Detach();
            if (_picker.TryGetTarget(out var picker))
            {
                picker.OnFollowedUploadFinished();
            }
        }
    }

    /// <summary>What the user may do with the files. Buttons for anything else are not shown.</summary>
    public WorkspacePermissions Permissions { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial ObservableCollection<PrintMetadataListItem> Files { get; set; } = [];

    public IReadOnlyList<FileSortOption> SortOptions => FileSortOption.All;

    /// <summary>
    /// The file order: the one last chosen in any file list, or newest first, as on the printer's screen.
    /// </summary>
    [ObservableProperty]
    public partial FileSortOption SelectedSort { get; set; } = FileSortOption.All[0];

    // Reuses the items, so loaded and pending thumbnails stay with their files.
    partial void OnSelectedSortChanged(FileSortOption value)
    {
        if (value is null)
        {
            return;
        }

        Files = new ObservableCollection<PrintMetadataListItem>(FileSortOption.Sort(Files, f => f.Metadata, value.Order));
        if (_settings is not null && _settings.ClientSettings.FileSortOrder != value.Order)
        {
            _settings.StartUpdate(s => s with { FileSortOrder = value.Order }, _logger);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(IsErrorVisible))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>
    /// The load failure with its Try again button. Hidden while the printer is offline: asking again cannot succeed then,
    /// and <see cref="IsOffline" /> already says why there are no files.
    /// </summary>
    public bool IsErrorVisible => HasError && !IsOffline;

    /// <summary>The printer answered and has no files; never true while loading, after a failure or while offline.</summary>
    public bool IsEmpty => !IsFilesLoading && !HasError && !IsOffline && Files.Count == 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsFilesLoading { get; set; }

    /// <summary>
    /// The printer is not connected, so its files cannot be asked for. Set by whoever follows the printer's state; while
    /// it is true the list cannot be loaded.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsErrorVisible))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyCanExecuteChangedFor(nameof(LoadDataCommand))]
    public partial bool IsOffline { get; set; }

    [ObservableProperty]
    public partial PrintMetadataListItem? SelectedItem { get; set; }

    [RelayCommand]
    private void Cancel()
    {
        _logger.LogDebug("FilePicker dialog cancelled for printer {PrinterId}", _printerId);
        StopLoadingThumbnails();
        this.ReturnResultFromOverlayDialog(null);
    }

    void IDismissibleDialog.Dismiss() => Cancel();

    [RelayCommand]
    private void Confirm()
    {
        if (SelectedItem is null)
        {
            return;
        }
        _logger.LogDebug("FilePicker dialog selected file '{FileName}' for printer {PrinterId}", SelectedItem.Metadata.FileName, _printerId);
        StopLoadingThumbnails();
        this.ReturnResultFromOverlayDialog(SelectedItem.Metadata);
    }

    [RelayCommand]
    private Task DeleteFile(CancellationToken cancellationToken) =>
        SelectedItem is { } selected ? DeleteItemAsync(selected, cancellationToken) : Task.CompletedTask;

    /// <summary>Deletes one file from the printer after asking, then shows the files that are left.</summary>
    internal async Task DeleteItemAsync(PrintMetadataListItem item, CancellationToken cancellationToken)
    {
        var fileName = item.Metadata.FileName;
        try
        {
            var confirm = new ConfirmViewModel($"Delete \"{fileName}\" from the printer? This cannot be undone.", "Delete");
            if (await this.ShowOverlayDialogAsync("Delete file", confirm) != true)
            {
                return;
            }

            _logger.LogInformation("Deleting file '{FileName}' on printer {PrinterId}", fileName, _printerId);
            await _printerCommands.DeleteFileAsync(_printerId, fileName, cancellationToken);
            await LoadData(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to delete file '{FileName}' on printer {PrinterId}", fileName, _printerId);
            throw;
        }
    }

    /// <summary>
    /// Copies one file from the printer to where the user chose, with its progress in a notification. Reports the outcome
    /// to the user and never throws: a half-written target is removed.
    /// </summary>
    internal async Task DownloadItemAsync(PrintMetadataListItem item, FileSaveTarget target, CancellationToken cancellationToken)
    {
        var fileName = item.Metadata.FileName;
        var targetOpened = false;
        var saved = false;
        try
        {
            async Task Download(IProgress<double?> progress, CancellationToken ct)
            {
                _logger.LogInformation("Downloading file '{FileName}' from printer {PrinterId}", fileName, _printerId);

                // The source first: when the printer cannot send the file, the user's target file is left alone.
                await using var source = await _printerCommands.OpenFileAsync(_printerId, fileName, ct);
                await using (var destination = await target.OpenAsync())
                {
                    targetOpened = true;
                    await source.CopyToAsync(destination, progress, ct, item.Metadata.FileSize);
                }

                saved = true;
            }

            if (_notifications is null)
            {
                await Download(new Progress<double?>(), cancellationToken);
                return;
            }

            await _notifications.RunWithProgressAsync("File downloading", fileName, Download, cancellationToken: cancellationToken);
            _notifications.ShowSuccess("File downloaded", fileName);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Downloading file '{FileName}' from printer {PrinterId} was cancelled", fileName, _printerId);
        }
        catch (AppException ex)
        {
            _logger.LogWarning("File '{FileName}' was not downloaded from printer {PrinterId}: {Reason}", fileName, _printerId, ex.Title);
            _notifications?.ShowError("File not downloaded", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to download file '{FileName}' from printer {PrinterId}", fileName, _printerId);
            _notifications?.ShowError("File not downloaded", "Something went wrong. Check the printer and the folder you chose, then try again.");
        }
        finally
        {
            if (targetOpened && !saved)
            {
                await DiscardTargetAsync(target, fileName);
            }
        }
    }

    // Opening the target emptied a file the user chose to replace, so the part that is left is worth no more than nothing.
    private async Task DiscardTargetAsync(FileSaveTarget target, string fileName)
    {
        if (target.DeleteAsync is not { } delete)
        {
            return;
        }

        try
        {
            await delete();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not remove the unfinished download of file '{FileName}'", fileName);
        }
    }

    private bool CanLoadData() => !IsOffline;

    // A failure is shown in the list (ErrorMessage) and not rethrown: this runs from buttons (Refresh, Try again), and an
    // exception escaping a button's command ends the app.
    [RelayCommand(CanExecute = nameof(CanLoadData))]
    private async Task LoadData(CancellationToken cancellationToken)
    {
        StopLoadingThumbnails();
        try
        {
            IsFilesLoading = true;
            ErrorMessage = null;
            _logger.LogDebug("Loading printer files for printer {PrinterId}", _printerId);
            var files = await _printerCommands.GetPrinterFilesAsync(_printerId, cancellationToken);
            Files = [with(
                FileSortOption.Sort(files.Select(x => new PrintMetadataListItem(x, [])), f => f.Metadata, SelectedSort.Order))];
            _logger.LogInformation("Loaded {FileCount} file(s) from printer {PrinterId}", Files.Count, _printerId);

            // Details and thumbnails fill in after the list is shown. An overlapping load may have started its own.
            StopLoadingThumbnails();
            _filled.Clear();
            if (!_fillPaused)
            {
                StartFillingIn();
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Loading printer files for printer {PrinterId} was cancelled", _printerId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load printer files for printer {PrinterId}", _printerId);
            ErrorMessage = ex is AppException ? ex.Message : "The files could not be loaded.";
        }
        finally
        {
            IsFilesLoading = false;
        }
    }

    /// <summary>Completes when every detail and thumbnail of the last load arrived, failed or was stopped.</summary>
    internal Task ThumbnailsLoading { get; private set; } = Task.CompletedTask;

    // Walks the files in the order they are shown, a batch at a time: first the details the listing left out, then
    // the thumbnails. The top of the list fills first, and a new sort order applies from the next batch on.
    private async Task FillInAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var batch = Files.Where(f => !_filled.Contains(f)).Take(DetailsBatchSize).ToList();
            if (batch.Count == 0)
            {
                return;
            }

            var pending = batch.Where(f => f.Metadata.DetailsPending).ToList();
            if (pending.Count > 0)
            {
                await FillDetailsAsync(pending, cancellationToken);
            }

            await LoadThumbnailsAsync(batch.Where(f => f.ThumbnailData is not { Length: > 0 }).ToList(), cancellationToken);

            // A batch cut short by a pause is asked for again when the fill resumes; what it already got is skipped.
            if (!cancellationToken.IsCancellationRequested)
            {
                _filled.UnionWith(batch);
            }
        }
    }

    private void StartFillingIn()
    {
        _thumbnails = new CancellationTokenSource();
        ThumbnailsLoading = FillInAsync(_thumbnails.Token);
    }

    /// <summary>
    /// Stops reading details and thumbnails for now, so something the user is waiting for, such as the start dialog's
    /// plan, does not queue behind them for the printer's few connections. <see cref="ResumeFillingIn"/> goes on from
    /// where it stopped.
    /// </summary>
    public void PauseFillingIn()
    {
        _fillPaused = true;
        StopLoadingThumbnails();
    }

    /// <summary>Goes on reading the details and thumbnails a pause stopped, skipping what was already read.</summary>
    public void ResumeFillingIn()
    {
        if (!_fillPaused)
        {
            return;
        }

        _fillPaused = false;
        if (_thumbnails is null && Files.Count > 0)
        {
            StartFillingIn();
        }
    }

    /// <summary>Whether the fill is paused (<see cref="PauseFillingIn"/>).</summary>
    internal bool IsFillPaused => _fillPaused;

    private async Task FillDetailsAsync(IReadOnlyList<PrintMetadataListItem> items, CancellationToken cancellationToken)
    {
        // One name that is not accepted would have the whole request refused.
        var names = items.Select(i => i.Metadata.FileName).Where(PrinterFileNameRules.IsValid).ToList();
        IReadOnlyList<PrintMetadata> details;
        try
        {
            details = names.Count == 0
                ? []
                : await _printerCommands.GetPrinterFileDetailsAsync(_printerId, names, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to read file details on printer {PrinterId}", _printerId);
            details = [];
        }

        // A file the printer did not describe keeps what the listing said, rather than "reading" for ever.
        var byName = details
            .GroupBy(d => d.FileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            item.Metadata = byName.TryGetValue(item.Metadata.FileName, out var read)
                ? read with { DetailsPending = false }
                : item.Metadata with { DetailsPending = false };
        }
    }

    /// <summary>Cancels the thumbnail requests of the last load.</summary>
    public void StopLoadingThumbnails()
    {
        _thumbnails?.Cancel();
        _thumbnails?.Dispose();
        _thumbnails = null;
    }

    // Runs on the UI thread, so each thumbnail is set there; the gate only limits open requests.
    private async Task LoadThumbnailsAsync(IReadOnlyList<PrintMetadataListItem> items, CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(ThumbnailConcurrency);
        await Task.WhenAll(items.Select(async item =>
        {
            try
            {
                await gate.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                // A cancelled request can pass its slot to a waiter before the waiter sees the cancellation.
                if (!cancellationToken.IsCancellationRequested)
                {
                    await TryGetThumbnail(item, cancellationToken);
                }
            }
            finally
            {
                gate.Release();
            }
        }));
    }

    private async Task TryGetThumbnail(PrintMetadataListItem item, CancellationToken cancellationToken)
    {
        var file = item.Metadata;
        if (string.IsNullOrWhiteSpace(file.FileName))
        {
            return;
        }

        // The cache is shared by all printers, and a file can be replaced under the same name.
        var key = $"{_printerId}/{file.FileName}/{file.FileSize}/{file.ModifiedAt?.UtcTicks}";
        try
        {
            if (_imageCache.TryGetBytes(key, out var bytes) && bytes is not null)
            {
                item.ThumbnailData = bytes;
                return;
            }

            var response = await _printerCommands.GetThumbnailAsync(_printerId, file.FileName, cancellationToken);
            if (response is not null)
            {
                _imageCache.Add(key, response.Data);
                item.ThumbnailData = response.Data;
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped by StopLoadingThumbnails.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to load thumbnail for file '{FileName}' on printer {PrinterId}", file.FileName, _printerId);
        }
    }

    /// <summary>The file being uploaded to the printer; null while no upload runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUploading))]
    [NotifyPropertyChangedFor(nameof(UploadStatus))]
    [NotifyCanExecuteChangedFor(nameof(UploadFileCommand))]
    public partial string? UploadingFileName { get; private set; }

    public bool IsUploading => UploadingFileName is not null;

    public string? UploadStatus => UploadingFileName is { } name ? $"Uploading \"{name}\"…" : null;

    private bool CanUploadFile() => !IsUploading;

    /// <summary>Asks the user whether to overwrite the file on the printer that the refusal names. Tests replace it.</summary>
    internal Func<string, CancellationToken, Task<bool>> AskToOverwrite { get; set; }

    private Task<bool> ShowOverwriteQuestionAsync(string refusal, CancellationToken cancellationToken) =>
        OverwriteConfirmation.AskAsync(
            this, "Overwrite file", new ConfirmViewModel($"{refusal} Overwrite it?", "Overwrite"), cancellationToken);

    /// <summary>Uploads a file whose content is opened here, so that one the computer cannot read is reported to the user like a failed upload.</summary>
    public async Task UploadFileAsync(string fileName, Func<Task<Stream>> openRead)
    {
        Stream stream;
        try
        {
            stream = await openRead();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "File '{FileName}' could not be read for upload to printer {PrinterId}", fileName, _printerId);
            _notifications?.ShowError("Upload failed", $"\"{fileName}\" could not be read.");
            return;
        }

        await using (stream)
        {
            // ExecuteAsync cancels the upload that is running before UploadFile can refuse this one, and a second file can
            // finish opening while the first is already being sent.
            if (IsUploading)
            {
                return;
            }

            await UploadFileCommand.ExecuteAsync(new UploadFileRequest(stream, fileName));
        }
    }

    // The outcome is reported here and never rethrown: this runs from a click handler, where an escaping exception
    // shows only a general message.
    [RelayCommand(CanExecute = nameof(CanUploadFile))]
    private async Task UploadFile(UploadFileRequest request, CancellationToken cancellationToken)
    {
        // ExecuteAsync does not check CanExecute, so a second upload started while one runs is refused here.
        if (IsUploading)
        {
            return;
        }

        var fileName = request.FileName;
        UploadingFileName = fileName;
        try
        {
            _logger.LogInformation("Uploading file '{FileName}' to printer {PrinterId}", fileName, _printerId);
            Task Upload(bool overwrite, IProgress<double?> progress, CancellationToken token)
            {
                if (overwrite)
                {
                    // The refused upload may have read it. A stream that cannot go back fails here instead of
                    // overwriting the printer's file with part of the new one.
                    request.Stream.Position = 0;
                }

                // Once the agent has it all, the printer still has to take it, which nothing reports: no longer a share.
                var content = new ProgressReadStream(request.Stream, share => progress.Report(share is >= 1 ? null : share), leaveOpen: true);
                return _printerCommands.UploadFileAsync(_printerId, content, fileName, overwrite, token);
            }

            var uploaded = await OverwriteConfirmation.SendAsync(
                _notifications, _printerId, fileName, Upload, AskToOverwrite, cancellationToken);
            if (!uploaded)
            {
                return;
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Uploading file '{FileName}' to printer {PrinterId} was cancelled", fileName, _printerId);
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to upload file '{FileName}' to printer {PrinterId}", fileName, _printerId);
            _notifications?.ShowError(
                "Upload failed",
                ex is AppException ? ex.Message : $"\"{fileName}\" could not be uploaded. The details are in the log.");
            return;
        }
        finally
        {
            UploadingFileName = null;
        }

        _notifications?.ShowSuccess("File uploaded", $"\"{fileName}\" is on the printer.");
        await LoadData(cancellationToken);
    }
}
