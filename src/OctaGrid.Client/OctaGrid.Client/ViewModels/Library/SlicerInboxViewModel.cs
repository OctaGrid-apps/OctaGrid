using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Library;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// The files slicers uploaded, until the user adds each to the library, sends it to a printer or discards it. A file
/// that is sent is added to the library first, which checks it and links it to the print history.
/// </summary>
public partial class SlicerInboxViewModel : ViewModelBase, IDialogParticipant
{
    private const string Unexpected = "Something went wrong. The details are in the log.";

    private readonly ConnectorCatalog _connectors;
    private readonly ISlicerInbox? _inbox;
    private readonly ILogger<SlicerInboxViewModel> _logger;
    private readonly WorkspacePermissions _permissions;
    private readonly IPrintersClient _printers;
    private readonly PrintRepeatServices _services;
    private readonly ApplicationState _state;

    public SlicerInboxViewModel(
        PrintRepeatServices services,
        IPrintersClient printers,
        ConnectorCatalog connectors,
        ApplicationState state,
        WorkspacePermissions? permissions = null,
        ISlicerInbox? inbox = null,
        ILogger<SlicerInboxViewModel>? logger = null)
    {
        _services = services;
        _printers = printers;
        _connectors = connectors;
        _state = state;
        _permissions = permissions ?? WorkspacePermissions.Unrestricted;
        _inbox = inbox;
        _logger = logger ?? NullLogger<SlicerInboxViewModel>.Instance;
        ChoosePrinter = (title, printers) => this.ShowOverlayDialogAsync(title, new PrinterChoiceViewModel(printers));
        AskToStart = ShowStartDialogAsync;
        AskToConfirm = (title, message, confirm, token) =>
            OverwriteConfirmation.AskAsync(this, title, new ConfirmViewModel(message, confirm), token);
        WeakReferenceMessenger.Default.Register<SlicerInboxChanged>(this, static (recipient, _) => ((SlicerInboxViewModel)recipient).Refresh());
        Refresh();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFiles))]
    public partial IReadOnlyList<SlicerFileRowViewModel> Files { get; private set; } = [];

    public bool HasFiles => Files.Count > 0;

    /// <summary>One file is dealt with at a time; the buttons of all files wait for it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddToLibraryCommand), nameof(SendToPrinterCommand), nameof(DiscardCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>The dialogs. Tests replace them, because a headless test has no one to answer a dialog.</summary>
    internal Func<string, IReadOnlyList<LibraryPrinterChoice>, Task<LibraryPrinterChoice?>> ChoosePrinter { get; set; }

    internal Func<PrintStartViewModel, Task<PrintStartChoices?>> AskToStart { get; set; }

    internal Func<string, string, string, CancellationToken, Task<bool>> AskToConfirm { get; set; }

    private bool IsIdle(SlicerFileRowViewModel? row) => !IsBusy;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task AddToLibrary(SlicerFileRowViewModel row) => ActAsync(row, "File not added", async (inbox, file) =>
    {
        var kept = await KeepInLibraryAsync(inbox, file);
        await inbox.RemoveAsync(file.Id, CancellationToken.None);
        _services.Notifications.ShowSuccess("File added", $"{kept.Name} is in the library.");
    });

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task SendToPrinter(SlicerFileRowViewModel row)
    {
        // Set when a print is to be offered: where the file went, which the user can navigate away from during the send.
        (Guid WorkspaceId, string FileName, LibraryPrinterChoice Printer)? print = null;
        await ActAsync(row, "File not sent", async (inbox, file) =>
        {
            if (!SlicerFileRowViewModel.IsPrintable(file) || _state.SelectedWorkspace is not { } workspace)
            {
                return;
            }

            var offersPrint = file.PrintRequested && _permissions.CanControlPrint;
            var candidates = await LibraryPrinterChoice.ForFileAsync(_printers, _connectors, workspace.Id, file.Name, CancellationToken.None);
            if (candidates.Count == 0)
            {
                _services.Notifications.ShowInfo("No printer for this file", $"None of the printers in this workspace can receive {file.Name}.");
                return;
            }

            if (await ChoosePrinter($"Send \"{file.Name}\"", candidates) is not { } printer)
            {
                return;
            }

            var kept = await KeepInLibraryAsync(inbox, file);
            if (!await OverwriteConfirmation.SendAsync(
                _services.Notifications,
                printer.PrinterId,
                kept.Name,
                (overwrite, _, token) => _services.Library.SendToPrinterAsync(kept.Id, printer.PrinterId, overwrite, token),
                (refusal, token) => AskToConfirm("Overwrite file", $"{refusal} Overwrite it?", "Overwrite", token),
                CancellationToken.None))
            {
                return;
            }

            print = offersPrint ? (workspace.Id, kept.Name, printer) : null;
            _services.Notifications.ShowSuccess("File sent", $"{kept.Name} is on {printer.Name}.");
            await inbox.RemoveAsync(file.Id, CancellationToken.None);
        });

        if (print is { } offer)
        {
            await OfferPrintAsync(offer.WorkspaceId, offer.FileName, offer.Printer);
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task Discard(SlicerFileRowViewModel row) => ActAsync(row, "File not discarded", async (inbox, file) =>
    {
        if (await AskToConfirm("Discard file", $"Discard \"{file.Name}\"? This cannot be undone.", "Discard", CancellationToken.None))
        {
            await inbox.RemoveAsync(file.Id, CancellationToken.None);
        }
    });

    // The slicer's "upload and print" only opens the start dialog: nothing prints until the user confirms there.
    private async Task OfferPrintAsync(Guid workspaceId, string fileName, LibraryPrinterChoice printer)
    {
        try
        {
            var state = (await _printers.GetPrinterAsync(workspaceId, printer.PrinterId, CancellationToken.None)).State;
            if (state is not (UniversalPrinterState.Idle or UniversalPrinterState.Completed or UniversalPrinterState.Cancelled or UniversalPrinterState.Failed))
            {
                _services.Notifications.ShowInfo("Print not started", $"{printer.Name} is not ready. Start the print from its page later.");
                return;
            }

            var start = new PrintStartViewModel(printer.PrinterId, printer.Name, fileName, _services.PrinterCommands, watcher: _services.Watcher);
            if (await start.AskAsync(AskToStart, CancellationToken.None) is not null)
            {
                _logger.LogInformation("User started a file received from a slicer on printer {PrinterId}", printer.PrinterId);
                _services.Notifications.ShowSuccess("Print started", $"{fileName} is starting on {printer.Name}.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start a file received from a slicer on printer {PrinterId}", printer.PrinterId);
            _services.Notifications.ShowError("Print not started", ex is AppException ? ex.Message : Unexpected);
        }
    }

    private async Task<PrintStartChoices?> ShowStartDialogAsync(PrintStartViewModel start)
    {
        _ = start.LoadCommand.ExecuteAsync(null).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return await this.ShowOverlayDialogAsync($"Print on {start.PrinterName}", start);
    }

    // The library file an earlier try made is used again, unless the user deleted it since.
    private async Task<LibraryFileResponse> KeepInLibraryAsync(ISlicerInbox inbox, SlicerFile file)
    {
        var library = await _services.Library.GetLibraryAsync(_state.GetWorkspaceId(), CancellationToken.None);
        if (library.Files.FirstOrDefault(f => f.Id == file.LibraryFileId) is { } existing)
        {
            return existing;
        }

        LibraryFileResponse? added = null;
        await _services.Notifications.RunWithProgressAsync("Adding to the library", file.Name, async (progress, token) =>
        {
            await using var content = new ProgressReadStream(inbox.OpenRead(file.Id), progress.Report);
            added = await _services.Library.AddFileAsync(library.RootFolderId, content, file.Name, token);
        });
        await inbox.SetLibraryFileAsync(file.Id, added!.Id, CancellationToken.None);
        return added;
    }

    // Reports a failure and never rethrows: these run from buttons, where an escaping exception ends the app.
    private async Task ActAsync(SlicerFileRowViewModel row, string failureTitle, Func<ISlicerInbox, SlicerFile, Task> act)
    {
        // The file as it is now: the row may be older than the last try.
        if (_inbox is not { } inbox || inbox.Files.FirstOrDefault(f => f.Id == row.File.Id) is not { } file)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await act(inbox, file);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("An action on slicer file {FileId} was cancelled", file.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An action on slicer file {FileId} failed: {Failure}", file.Id, failureTitle);
            _services.Notifications.ShowError(failureTitle, ex is AppException ? ex.Message : Unexpected);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Refresh() => Files = _inbox?.Files.Select(f => new SlicerFileRowViewModel(this, f)).ToList() ?? [];
}

/// <summary>An uploaded file as a row.</summary>
/// <param name="Owner">The list, whose commands the row's buttons run.</param>
public sealed record SlicerFileRowViewModel(SlicerInboxViewModel Owner, SlicerFile File)
{
    public string Name => File.Name;

    /// <summary>A project that was not sliced is never offered to a printer.</summary>
    public bool CanPrint => IsPrintable(File);

    public string DetailsText => LibraryFileRowViewModel.Details(
        File.LibraryFileId is null ? null : "Already in the library",
        File.Format,
        new PrintMetadata(
            File.Name,
            File.SizeBytes,
            MaterialType: File.MaterialType,
            NozzleDiameter: File.NozzleDiameter,
            EstimatedTimeSeconds: File.EstimatedTimeSeconds,
            FilamentWeightGrams: File.FilamentWeightGrams));

    public string SizeText => PrintFileText.Size(File.SizeBytes);

    public string? ReceivedText => PrintFileText.Date(File.ReceivedAt);

    internal static bool IsPrintable(SlicerFile file) => file.Format != LibraryFileFormat.ProjectThreeMf;
}
