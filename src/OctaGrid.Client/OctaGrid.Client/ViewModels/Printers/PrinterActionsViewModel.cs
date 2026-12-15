using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Permissions;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// What a printer can do on request (a light, a Klipper macro), for its page. Only the actions the user may run are
/// listed; the backend checks again. An action outside its printer states stays listed but disabled, and every action
/// that can change what the printer does is confirmed first.
/// </summary>
public partial class PrinterActionsViewModel : ViewModelBase, IDialogParticipant
{
    private readonly IPrinterCommandsClient _commands;
    private readonly ILogger<PrinterActionsViewModel> _logger;
    private readonly INotificationService? _notifications;
    private readonly WorkspacePermissions _permissions;
    private readonly Guid _printerId;
    private UniversalPrinterState _state = UniversalPrinterState.Offline;

    public PrinterActionsViewModel(
        Guid printerId,
        IPrinterCommandsClient commands,
        WorkspacePermissions? permissions = null,
        ILogger<PrinterActionsViewModel>? logger = null,
        INotificationService? notifications = null)
    {
        _printerId = printerId;
        _commands = commands;
        _permissions = permissions ?? WorkspacePermissions.Unrestricted;
        _logger = logger ?? NullLogger<PrinterActionsViewModel>.Instance;
        _notifications = notifications;
        AskToConfirm = ShowConfirmAsync;
    }

    /// <summary>Asks the user to confirm: title, question, text of the confirm button. Replaced in tests.</summary>
    internal Func<string, string, string, Task<bool>> AskToConfirm { get; set; }

    public ObservableCollection<PrinterActionItemViewModel> Actions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoading { get; private set; }

    /// <summary>Why the actions could not be read; null when they were.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoadError), nameof(IsEmpty))]
    public partial string? LoadError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoaded { get; private set; }

    public bool HasLoadError => LoadError is not null;

    /// <summary>The printer was asked and offers nothing this user may run.</summary>
    public bool IsEmpty => IsLoaded && !IsLoading && !HasLoadError && Actions.Count == 0;

    /// <summary>The printer's current state, which decides the actions that can run now.</summary>
    public UniversalPrinterState State
    {
        get => _state;
        set
        {
            _state = value;
            foreach (var item in Actions)
            {
                Describe(item);
            }
        }
    }

    [RelayCommand]
    private async Task Load(CancellationToken cancellationToken)
    {
        IsLoading = true;
        try
        {
            var actions = await _commands.GetPrinterActionsAsync(_printerId, cancellationToken);
            Actions.Clear();
            foreach (var action in actions.Where(MayRun))
            {
                var item = new PrinterActionItemViewModel(action, RunAsync);
                Describe(item);
                Actions.Add(item);
            }

            LoadError = null;
            IsLoaded = true;
        }
        catch (AppException ex)
        {
            LoadError = ex.Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to read the actions of printer {PrinterId}", _printerId);
            LoadError = "The printer's actions could not be read.";
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    private bool MayRun(PrinterActionDescriptor action) => _permissions.Has(PrinterActionPermissions.For(action.Danger));

    private void Describe(PrinterActionItemViewModel item)
    {
        // An offline printer runs nothing, whatever the action declares.
        if (_state is UniversalPrinterState.Offline or UniversalPrinterState.Connecting)
        {
            item.IsAvailable = false;
            item.UnavailableReason = "The printer is not connected.";
            return;
        }

        var states = item.Action.AvailableStates;
        item.IsAvailable = states.Contains(_state);
        item.UnavailableReason = item.IsAvailable
            ? null
            : states.Count == 0
                ? "This action cannot run now."
                : $"Available when the printer is {string.Join(" or ", states.Distinct())}.";
    }

    private async Task RunAsync(PrinterActionItemViewModel item, bool? on)
    {
        var action = item.Action;
        item.IsRunning = true;
        try
        {
            if (action.Danger >= PrinterActionDanger.Medium && !await AskToConfirm(ConfirmTitle(action, on), ConfirmQuestion(action), ConfirmText(on)))
            {
                return;
            }

            _logger.LogInformation("User ran action {ActionId} on printer {PrinterId}", action.Id, _printerId);
            await _commands.RunPrinterActionAsync(_printerId, new PrinterActionRun(action.Id, new Dictionary<string, string>(), on), CancellationToken.None);
            if (on is not null)
            {
                item.IsOn = on;
            }
        }
        catch (AppException ex)
        {
            _notifications?.ShowError($"{action.Name} did not run", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to run action {ActionId} on printer {PrinterId}", action.Id, _printerId);
            _notifications?.ShowError($"{action.Name} did not run", "Something went wrong. Check the printer and try again.");
        }
        finally
        {
            item.IsRunning = false;
        }
    }

    private static string ConfirmTitle(PrinterActionDescriptor action, bool? on) => on switch
    {
        true => $"Turn on {action.Name}?",
        false => $"Turn off {action.Name}?",
        null => $"Run {action.Name}?",
    };

    private static string ConfirmQuestion(PrinterActionDescriptor action)
    {
        var what = action.Description ?? (action.Source == PrinterActionSource.Discovered
            ? "This is a macro on the printer. OctaGrid cannot tell what it does."
            : null);
        var warning = action.Danger >= PrinterActionDanger.High
            ? "It can damage the printer or the print, or hurt someone nearby. Run it only when that is safe."
            : "It can heat or move the printer. Make sure nothing is in the way.";
        return what is null ? warning : $"{what}{Environment.NewLine}{Environment.NewLine}{warning}";
    }

    private static string ConfirmText(bool? on) => on switch
    {
        true => "Turn on",
        false => "Turn off",
        null => "Run",
    };

    private async Task<bool> ShowConfirmAsync(string title, string message, string confirmText) =>
        await this.ShowOverlayDialogAsync(title, new ConfirmViewModel(message, confirmText)) == true;
}
