using System.Collections.ObjectModel;
using System.Runtime.ExceptionServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// Asked before a print starts: which plate, with which options, and that the build plate is clear. Starting a print
/// moves the printer, so nothing starts until the user confirms here. Printers whose connector offers no choices get
/// only the confirmation. The dialog sends the start itself and stays open when the start is refused, so the user can
/// correct it; it watches the printer meanwhile, to offer the spools that are loaded now.
/// </summary>
public partial class PrintStartViewModel : ViewModelBase, IDialogParticipant<PrintStartChoices>, IDismissibleDialog
{
    private readonly IPrinterCommandsClient _commands;
    private readonly ILogger<PrintStartViewModel> _logger;
    private readonly Guid _printerId;
    private readonly PrintStartChoices? _previous;
    private readonly PrinterWatcher? _watcher;
    private CancellationToken _asking;
    private ExceptionDispatchInfo? _failure;
    private ExceptionDispatchInfo? _refusal;
    private Task<PrintStartChoices?>? _sending;
    private Task<PrintStartChoices?>? _sentAsClosed;
    private bool _isClosed;
    private PrintStartPlan? _plan;
    private IReadOnlyList<PrinterSpool>? _spools;

    /// <param name="previous">The choices of a print being repeated, chosen again where the file still offers them.</param>
    /// <param name="warning">Something the user should know before starting, such as that the file may have changed.</param>
    /// <param name="watcher">Gets the printer's telemetry while the dialog is open; without it no spools can be chosen unless something else shows the printer.</param>
    public PrintStartViewModel(
        Guid printerId,
        string printerName,
        string fileName,
        IPrinterCommandsClient commands,
        ILogger<PrintStartViewModel>? logger = null,
        PrintStartChoices? previous = null,
        string? warning = null,
        PrinterWatcher? watcher = null)
    {
        _printerId = printerId;
        PrinterName = printerName;
        FileName = fileName;
        _commands = commands;
        _logger = logger ?? NullLogger<PrintStartViewModel>.Instance;
        _previous = previous;
        Warning = warning;
        _watcher = watcher;
    }

    public string PrinterName { get; }

    public string FileName { get; }

    public string? Warning { get; }

    public bool HasWarning => !string.IsNullOrEmpty(Warning);

    public ObservableCollection<PrintPlateViewModel> Plates { get; } = [];

    public ObservableCollection<SettingFieldViewModel> Options { get; } = [];

    /// <summary>Several plates to choose from; a file with one plate shows no choice.</summary>
    public bool HasPlateChoice => Plates.Count > 1;

    public bool HasOptions => Options.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReady))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(IsReady))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>The plan is loaded (or the connector offers none), so the choices can be shown.</summary>
    public bool IsReady => !IsLoading && !HasError;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial PrintPlateViewModel? SelectedPlate { get; set; }

    /// <summary>What the connector says about the spools it cannot print from; null when nothing.</summary>
    public string? SpoolNotice => _plan?.SpoolNotice;

    public bool HasSpoolNotice => !string.IsNullOrEmpty(SpoolNotice);

    /// <summary>The start was sent and its answer has not come yet.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyCanExecuteChangedFor(nameof(LoadCommand))]
    [NotifyPropertyChangedFor(nameof(CancelText))]
    public partial bool IsStarting { get; set; }

    /// <summary>A start that was sent cannot be cancelled here: closing the dialog leaves it to go on.</summary>
    public string CancelText => IsStarting ? "Close" : "Cancel";

    /// <summary>Why the last start was refused; nothing was started.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStartError))]
    public partial string? StartError { get; set; }

    public bool HasStartError => !string.IsNullOrEmpty(StartError);

    /// <summary>The user confirmed that nothing is left on the build plate.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial bool IsPlateClear { get; set; }

    /// <summary>
    /// Shows the dialog with <paramref name="ask"/> and returns what the print was started with; null when the user
    /// cancelled. While it is open the printer is watched and its spools are followed. When the user closes it while a start
    /// is being sent, this waits for the answer.
    /// </summary>
    /// <remarks>
    /// Throws what made a start fail that may have reached the printer: such a start is not offered again here. Also throws a
    /// refusal that came after the dialog was closed, because it can no longer show it.
    /// </remarks>
    internal async Task<PrintStartChoices?> AskAsync(Func<PrintStartViewModel, Task<PrintStartChoices?>> ask, CancellationToken cancellationToken)
    {
        _asking = cancellationToken;

        // Registered first: the watch brings the printer's current state.
        WeakReferenceMessenger.Default.Register<PrinterTelemetryData, Guid>(
            this, _printerId, static (recipient, message) => ((PrintStartViewModel)recipient).ShowSpools(message.Value.Spools));
        PrintStartChoices? choices;
        try
        {
            using var watch = _watcher?.Watch(_printerId);
            using var cancelled = cancellationToken.Register(LoadCommand.Cancel);
            choices = await ask(this);
        }
        finally
        {
            // Reading the file can take a while; once the dialog is closed nobody waits for it.
            LoadCommand.Cancel();
            WeakReferenceMessenger.Default.Unregister<PrinterTelemetryData, Guid>(this, _printerId);
            _sentAsClosed ??= IsStarting ? _sending : null;
            _isClosed = true;
        }

        if (choices is null && _sentAsClosed is { } sent)
        {
            choices = await sent;
            _refusal?.Throw();
        }

        _failure?.Throw();
        return choices;
    }

    /// <summary>Follows what the printer has loaded. Null, such as from an offline printer, says nothing about the spools.</summary>
    internal void ShowSpools(IReadOnlyList<PrinterSpool>? spools)
    {
        if (spools is null)
        {
            return;
        }

        _spools = spools;

        // While a start is sent its spools stay as the user confirmed them; SubmitAsync shows these afterwards.
        if (IsStarting)
        {
            return;
        }

        foreach (var plate in Plates)
        {
            plate.ShowSpools(spools);
        }
    }

    private bool CanLoad() => !IsStarting;

    [RelayCommand(CanExecute = nameof(CanLoad))]
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        // Reading the file again keeps the plate, options and chosen spools on screen.
        var isShown = _plan is not null;
        var previous = isShown ? Choices() : _previous;
        var shownPlates = Plates.ToList();
        IsLoading = true;
        ErrorMessage = null;
        StartError = null;
        try
        {
            _plan = await _commands.GetPrintStartPlanAsync(_printerId, FileName, cancellationToken);
            Plates.Clear();
            Options.Clear();
            SelectedPlate = null;
            if (_plan is { Plates.Count: 0 })
            {
                // A plan must offer a plate to start; without one, Start would stay disabled with no reason given.
                ErrorMessage = "The file has no plate to print.";
            }
            else if (_plan is not null)
            {
                foreach (var plate in _plan.Plates)
                {
                    var row = new PrintPlateViewModel(plate);
                    row.SpoolsChanged += (_, _) => StartCommand.NotifyCanExecuteChanged();
                    Plates.Add(row);
                    if (_spools is { } spools)
                    {
                        row.ShowSpools(spools);
                    }

                    if (shownPlates.FirstOrDefault(p => p.Number == row.Number) is { } shown)
                    {
                        row.Restore(shown);
                    }
                }

                foreach (var option in _plan.Options)
                {
                    var value = previous?.Options?.GetValueOrDefault(option.Key) ?? option.DefaultValue ?? string.Empty;
                    Options.Add(new SettingFieldViewModel(option, value));
                }

                // The plate on screen even when it is still blocked, or the one printed before, else the first that can
                // start, so a click on Start does what the user most likely wants.
                SelectedPlate = Plates.FirstOrDefault(p => p.Number == previous?.Plate && (isShown || p.CanStart))
                    ?? Plates.FirstOrDefault(p => p is { CanStart: true, HasSpools: true })
                    ?? Plates.FirstOrDefault(p => p.CanStart)
                    ?? Plates.FirstOrDefault();
            }

            OnPropertyChanged(nameof(HasPlateChoice));
            OnPropertyChanged(nameof(HasOptions));
            OnPropertyChanged(nameof(SpoolNotice));
            OnPropertyChanged(nameof(HasSpoolNotice));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AppException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read how to start '{FileName}' on printer {PrinterId}", FileName, _printerId);
            ErrorMessage = "OctaGrid could not read the file from the printer. Check the printer and try again.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private bool CanStart() =>
        IsReady && !IsStarting && IsPlateClear && (_plan is null || SelectedPlate is { CanStart: true, HasSpools: true });

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync(CancellationToken cancellationToken)
    {
        // Every option is checked, not just up to the first bad one, so each shows its own problem.
        if (!CanStart() || Options.Where(o => !o.Validate()).ToList() is { Count: > 0 })
        {
            return;
        }

        var choices = Choices();
        var isStarted = await SubmitAsync(choices, cancellationToken);
        if (!_isClosed && (isStarted || _failure is not null))
        {
            this.ReturnResultFromOverlayDialog(isStarted ? choices : null);
        }
    }

    /// <summary>
    /// Sends the start. False when it did not go through: refused, which <see cref="StartError"/> explains, or failed in a
    /// way that may have started the print, which <see cref="AskAsync"/> throws.
    /// </summary>
    internal async Task<bool> SubmitAsync(PrintStartChoices choices, CancellationToken cancellationToken = default)
    {
        _sending = SendAsync(choices, cancellationToken);
        return await _sending is not null;
    }

    private async Task<PrintStartChoices?> SendAsync(PrintStartChoices choices, CancellationToken cancellationToken)
    {
        IsStarting = true;
        StartError = null;
        _refusal = null;
        try
        {
            _logger.LogInformation("User starting '{FileName}' on printer {PrinterId} ('{PrinterName}'), plate {Plate}, chosen spools: {HasChosenSpools}",
                FileName, _printerId, PrinterName, choices.Plate, choices.Spools is not null);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _asking);
            await _commands.StartPrintJobAsync(_printerId, FileName, choices, linked.Token);
            return choices;
        }
        catch (Exception ex) when (ex is ValidationException or NotFoundException or StorageUnavailableException)
        {
            // These say that nothing was sent or that the printer refused, so the user may change something and start again.
            _logger.LogWarning(ex, "Starting '{FileName}' on printer {PrinterId} was refused", FileName, _printerId);
            StartError = ex.Message;
            _refusal = ExceptionDispatchInfo.Capture(ex);
            return null;
        }
        catch (Exception ex)
        {
            _failure = ExceptionDispatchInfo.Capture(ex);
            return null;
        }
        finally
        {
            IsStarting = false;
            ShowSpools(_spools);
        }
    }

    /// <summary>What the user chose; for a connector without choices, an empty set.</summary>
    internal PrintStartChoices Choices() =>
        _plan is null
            ? new PrintStartChoices()
            : new PrintStartChoices(
                SelectedPlate?.Number,
                Options.ToDictionary(o => o.Key, o => o.Value, StringComparer.Ordinal))
            {
                ShownFilaments = SelectedPlate?.Plate.Filaments,
                Spools = SelectedPlate?.ChosenSpools(),
            };

    [RelayCommand]
    private void Cancel()
    {
        // Kept here: the answer can come before the closed dialog hands back control.
        _sentAsClosed = IsStarting ? _sending : null;
        _isClosed = true;
        this.ReturnResultFromOverlayDialog(null);
    }

    void IDismissibleDialog.Dismiss() => Cancel();
}
