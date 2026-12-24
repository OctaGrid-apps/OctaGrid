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
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// What a printer can do on request (a light, a Klipper macro), for its page and its dashboard card. Only the actions the user may run are
/// listed; the backend checks again. An action outside its printer states stays listed but disabled, and every action
/// that can change what the printer does is confirmed first; one with parameters asks for its values in the same step.
/// <para>
/// With Expert mode on, a user who may send commands also writes the printer's own actions here (G-code), when
/// its connector can run them.
/// </para>
/// <para>
/// With Expert mode on, a user who may send commands also changes how the connector offers an action (its look, danger
/// and states) from the action's context menu. The agent applies the change, so a changed danger decides who may run it.
/// </para>
/// <para>
/// The actions are grouped by where they come from, after the pinned ones, whose first few the printer's dashboard card
/// shows too. A user who may manage the printer arranges them in edit mode
/// (<see cref="IsEditing" />): hidden actions are listed too, marked, an action is dragged to another place in its group,
/// and none runs. Hiding, showing again, pinning and unpinning are in an action's context menu. Hiding only
/// changes what is shown: the printer still runs a hidden action.
/// </para>
/// </summary>
public partial class PrinterActionsViewModel : ViewModelBase, IDialogParticipant
{
    /// <summary>How many pinned actions fit on the printer's dashboard card.</summary>
    public const int MaxDashboardActions = 4;

    // A printer accepts a command and queues it long before it is done, so the answer alone does not stop a double press.
    private static readonly TimeSpan PauseAfterRun = TimeSpan.FromSeconds(2);

    private readonly IPrinterCommandsClient _commands;
    private readonly ILogger<PrinterActionsViewModel> _logger;
    private readonly INotificationService? _notifications;
    private readonly WorkspacePermissions _permissions;
    private readonly Guid _printerId;
    private readonly TimeProvider _timeProvider;
    private UniversalPrinterState _state = UniversalPrinterState.Offline;
    private Dictionary<string, PrinterActionOverride> _overrides = [];

    public PrinterActionsViewModel(
        Guid printerId,
        IPrinterCommandsClient commands,
        WorkspacePermissions? permissions = null,
        ILogger<PrinterActionsViewModel>? logger = null,
        INotificationService? notifications = null,
        bool supportsCommands = false,
        TimeProvider? timeProvider = null)
    {
        _printerId = printerId;
        _timeProvider = timeProvider ?? TimeProvider.System;
        SupportsCommands = supportsCommands;
        _commands = commands;
        _permissions = permissions ?? WorkspacePermissions.Unrestricted;
        _logger = logger ?? NullLogger<PrinterActionsViewModel>.Instance;
        _notifications = notifications;
        AskToConfirm = ShowConfirmAsync;
        AskForValues = ShowRunDialogAsync;
        AskToEdit = ShowEditorAsync;
        AskToCustomize = ShowCustomizeAsync;
        AskToClearRemoved = ShowRemovedAsync;
    }

    /// <summary>Opens the dialog that changes one of the connector's actions; the saved change, or null. Replaced in tests.</summary>
    internal Func<string, PrinterActionCustomizeViewModel, Task<PrinterActionOverride?>> AskToCustomize { get; set; }

    /// <summary>Asks for an action's values and confirms it: title and dialog; null when cancelled. Replaced in tests.</summary>
    internal Func<string, PrinterActionRunViewModel, Task<IReadOnlyDictionary<string, string>?>> AskForValues { get; set; }

    /// <summary>Opens the editor of a printer's own action; the saved action, or null. Replaced in tests.</summary>
    internal Func<string, UserActionEditorViewModel, Task<UserPrinterAction?>> AskToEdit { get; set; }

    /// <summary>
    /// Other people may use the workspace (Remote mode), so the danger picker also says who may run an action. Local mode
    /// has a single user, to whom that means nothing. Set by the page.
    /// </summary>
    public bool IsSharedWorkspace { get; set; }

    /// <summary>
    /// The printer's name, for questions asked where other printers are on screen; null where the page already says it.
    /// </summary>
    internal Func<string>? PrinterName { get; init; }

    /// <summary>True when the printer's connector can run the printer's own actions, which are G-code.</summary>
    public bool SupportsCommands { get; }

    /// <summary>Whether the user turned Expert mode on; set by the page, which follows the setting.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditUserActions), nameof(CanCustomizeActions), nameof(ShowExpertModeHint))]
    public partial bool IsExpertMode { get; set; }

    /// <summary>The user may write the printer's own actions here: Expert mode, the permission and a connector that can run them.</summary>
    public bool CanEditUserActions => SupportsCommands && IsExpertMode && _permissions.CanSendCommands;

    /// <summary>The user could write the printer's own actions here if Expert mode were on.</summary>
    public bool ShowExpertModeHint => SupportsCommands && !IsExpertMode && _permissions.CanSendCommands;

    /// <summary>The user may change the connector's actions here: Expert mode and the permission to send commands.</summary>
    public bool CanCustomizeActions => IsExpertMode && _permissions.CanSendCommands;

    partial void OnIsExpertModeChanged(bool value)
    {
        foreach (var item in Actions)
        {
            item.CanEdit = CanEditUserActions && item.IsUserDefined;
            item.CanCustomize = CanCustomizeActions && !item.IsUserDefined;
            Describe(item);
        }
    }

    /// <summary>The user may arrange the actions in edit mode: move them, hide them and show them again.</summary>
    public bool CanArrange => _permissions.CanManagePrinters;

    /// <summary>
    /// Edit mode: every action is listed, hidden ones too, so they can be shown again; actions are dragged within their
    /// group, and clicking one does not run it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRemovedActions))]
    public partial bool IsEditing { get; set; }

    partial void OnIsEditingChanged(bool value)
    {
        Regroup();
        _ = RefreshRemovedAsync();
    }

    /// <summary>
    /// The listed actions: the pinned ones, then the others grouped by where they come from. A group with nothing to list
    /// is left out.
    /// </summary>
    public ObservableCollection<PrinterActionGroupViewModel> Groups { get; } = [];

    /// <summary>The pinned actions the printer's dashboard card shows: the first few that are not hidden.</summary>
    public ObservableCollection<PrinterActionItemViewModel> DashboardActions { get; } = [];

    public bool HasDashboardActions => DashboardActions.Count > 0;

    /// <summary>The printer did not list every pinned action, for example because it has not read its macros yet.</summary>
    internal bool IsMissingPinned => _pinnedIds.Except(_listedIds, StringComparer.Ordinal).Any();

    /// <summary>How many of the listed actions are hidden.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AllHidden))]
    public partial int HiddenCount { get; private set; }

    /// <summary>Every action is hidden and the card is not in edit mode, so the card would be empty.</summary>
    public bool AllHidden => HiddenCount > 0 && HiddenCount == Actions.Count && !IsEditing;

    private static readonly PrinterActionSource[] GroupOrder =
        [PrinterActionSource.BuiltIn, PrinterActionSource.Discovered, PrinterActionSource.UserDefined];

    private void Regroup()
    {
        Groups.Clear();
        var editing = IsEditing && CanArrange;
        foreach (var item in Actions)
        {
            item.IsEditing = editing;
        }

        var pinned = Actions.Where(a => a.IsPinned).OrderBy(a => _pinnedIds.IndexOf(a.Action.Id)).ToList();
        var shownPins = pinned.Where(a => editing || !a.IsHidden).ToList();
        if (shownPins.Count > 0)
        {
            Groups.Add(new PrinterActionGroupViewModel(null, shownPins) { Owner = this });
        }

        DashboardActions.Clear();
        foreach (var item in pinned.Where(a => !a.IsHidden).Take(MaxDashboardActions))
        {
            DashboardActions.Add(item);
        }

        OnPropertyChanged(nameof(HasDashboardActions));

        foreach (var source in GroupOrder)
        {
            var items = Actions.Where(a => a.Action.Source == source && !a.IsPinned && (editing || !a.IsHidden)).ToList();
            if (items.Count > 0)
            {
                Groups.Add(new PrinterActionGroupViewModel(source, items) { Owner = this });
            }
        }

        HiddenCount = Actions.Count(a => a.IsHidden);
        OnPropertyChanged(nameof(AllHidden));
    }

    [RelayCommand]
    private Task HideAction(PrinterActionItemViewModel item) => SetHiddenAsync(item, true);

    [RelayCommand]
    private Task UnhideAction(PrinterActionItemViewModel item) => SetHiddenAsync(item, false);

    /// <summary>Hides the actions of a group that need setup; those that can run stay.</summary>
    [RelayCommand]
    private async Task HideUnsetActions(PrinterActionGroupViewModel group)
    {
        try
        {
            foreach (var item in group.Items.Where(i => i.NeedsSetup && i.CanHide).ToList())
            {
                await SaveHiddenAsync(item, true);
            }
        }
        catch (AppException ex)
        {
            _notifications?.ShowError("Not every action was hidden", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to hide the actions of printer {PrinterId} that need setup", _printerId);
            _notifications?.ShowError("Not every action was hidden", "Something went wrong. Try again.");
        }
        finally
        {
            Regroup();
        }
    }

    private const int MaxPinAttempts = 3;

    private bool CanChangePins => !IsMoving;

    [RelayCommand(CanExecute = nameof(CanChangePins))]
    private Task PinAction(PrinterActionItemViewModel item) =>
        item.CanPin
            ? SavePinsAsync(item, pins => pins.Contains(item.Action.Id) ? pins : [.. pins, item.Action.Id], "pinned")
            : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanChangePins))]
    private Task UnpinAction(PrinterActionItemViewModel item) =>
        item.CanUnpin
            ? SavePinsAsync(item, pins => pins.Where(id => id != item.Action.Id).ToList(), "unpinned")
            : Task.CompletedTask;

    private async Task SavePinsAsync(PrinterActionItemViewModel item, Func<IReadOnlyList<string>, IReadOnlyList<string>> change, string done)
    {
        if (IsMoving)
        {
            return;
        }

        IsMoving = true;
        try
        {
            var pins = await ChangeSavedPinsAsync(change);
            _savedChanges++;
            _pinnedIds = [.. pins];
            foreach (var action in Actions)
            {
                action.IsPinned = _pinnedIds.Contains(action.Action.Id);
            }

            Regroup();
        }
        catch (AppException ex)
        {
            _notifications?.ShowError($"{item.Name} was not {done}", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to change the pinned actions of printer {PrinterId}", _printerId);
            _notifications?.ShowError($"{item.Name} was not {done}", "Something went wrong. Try again.");
        }
        finally
        {
            IsMoving = false;
        }
    }

    // The whole list is saved, so it starts from the saved pins: others may have pinned something since it was read. A
    // change that is saved in between is read again, so neither is lost.
    private async Task<IReadOnlyList<string>> ChangeSavedPinsAsync(Func<IReadOnlyList<string>, IReadOnlyList<string>> change)
    {
        for (var attempt = 1; ; attempt++)
        {
            var saved = await _commands.GetPinnedPrinterActionsAsync(_printerId, CancellationToken.None);
            var defaults = Actions.Select(a => a.Action).Where(a => a.IsPinnedByDefault).ToList();
            var pins = change(saved.Resolve(defaults));
            var unpinned = saved.Unpinned.Union(defaults.Select(a => a.Id), StringComparer.Ordinal).Except(pins, StringComparer.Ordinal).ToList();
            try
            {
                await _commands.SetPinnedPrinterActionsAsync(
                    _printerId, new PrinterActionPins { PrinterVersion = saved.PrinterVersion, Pinned = pins, Unpinned = unpinned }, CancellationToken.None);
                return pins;
            }
            catch (ConflictException) when (attempt < MaxPinAttempts)
            {
                _logger.LogDebug("Printer {PrinterId} changed while its pins were saved; trying again", _printerId);
            }
        }
    }

    private async Task SetHiddenAsync(PrinterActionItemViewModel item, bool hidden)
    {
        if (!item.CanChangeVisibility || item.IsHidden == hidden)
        {
            return;
        }

        try
        {
            await SaveHiddenAsync(item, hidden);
            Regroup();
        }
        catch (AppException ex)
        {
            _notifications?.ShowError(hidden ? $"{item.Name} was not hidden" : $"{item.Name} was not shown", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to change whether action {ActionId} of printer {PrinterId} is hidden", item.Action.Id, _printerId);
            _notifications?.ShowError(hidden ? $"{item.Name} was not hidden" : $"{item.Name} was not shown", "Something went wrong. Try again.");
        }
    }

    private async Task SaveHiddenAsync(PrinterActionItemViewModel item, bool hidden)
    {
        await _commands.SetPrinterActionHiddenAsync(_printerId, item.Action.Id, hidden, CancellationToken.None);
        _savedChanges++;
        item.IsHidden = hidden;
        Shown(item).IsHidden = hidden;
    }

    /// <summary>Asks the user to confirm: title, question, text of the confirm button. Replaced in tests.</summary>
    internal Func<string, ConfirmViewModel, Task<bool>> AskToConfirm { get; set; }

    public ObservableCollection<PrinterActionItemViewModel> Actions { get; } = [];

    // Every action the printer listed, also those the user may not run: a saved order lists them all.
    private List<string> _listedIds = [];

    // The pinned actions in their order, also those the printer did not list or the user may not run.
    private List<string> _pinnedIds = [];

    // Counts the saved pins, hides and moves, so that a load that started before one does not show the state before it.
    private int _savedChanges;
    private bool _changedWhileLoading;
    private bool _isQuietLoad;
    private int _pinsRequest;

    /// <summary>A move or a pin is being saved; until then no other can start, since it has to start from the saved order.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DropActionCommand), nameof(PinActionCommand), nameof(UnpinActionCommand))]
    public partial bool IsMoving { get; private set; }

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
            if (_state == value)
            {
                return;
            }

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
        IsLoading = !_isQuietLoad;
        _isQuietLoad = false;
        try
        {
            do
            {
                _changedWhileLoading = false;
                var savedChanges = _savedChanges;
                var pins = await _commands.GetPinnedPrinterActionsAsync(_printerId, cancellationToken);
                var actions = await _commands.GetPrinterActionsAsync(_printerId, cancellationToken);
                var hidden = (await _commands.GetHiddenPrinterActionsAsync(_printerId, cancellationToken)).ToHashSet(StringComparer.Ordinal);
                var overrides = await _commands.GetPrinterActionOverridesAsync(_printerId, cancellationToken);

                // A newer load cancels this one, whose answers may be older.
                cancellationToken.ThrowIfCancellationRequested();
                if (savedChanges != _savedChanges)
                {
                    _changedWhileLoading = true;
                    continue;
                }

                _overrides = overrides
                    .GroupBy(o => o.ActionId, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
                var pinnedIds = pins.Resolve(actions).ToList();
                Show(
                    actions.Select(a => a.Id).ToList(),
                    pinnedIds,
                    actions.Where(MayRun).Select(a => CreateItem(a, hidden.Contains(a.Id), pinnedIds.Contains(a.Id))).ToList());
            }
            while (_changedWhileLoading);

            LoadError = null;
            IsLoaded = true;
            _ = RefreshRemovedAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            // The newer load that replaced this one shows the result, and reads any change reported since.
            return;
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
            // Only a newer load cancels this one, and it is still reading.
            if (!cancellationToken.IsCancellationRequested)
            {
                IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
            }
        }

        // The change was reported while a read failed, so nothing has shown it yet.
        if (HasLoadError && _changedWhileLoading)
        {
            await Load(cancellationToken);
        }
    }

    /// <summary>Reads the actions again in the background, after the printer said they changed.</summary>
    internal void Refresh()
    {
        // A running load is not cancelled for it, since something may be waiting for that one; it reads once more.
        if (LoadCommand.IsRunning)
        {
            _changedWhileLoading = true;
            return;
        }

        _isQuietLoad = true;
        _ = LoadCommand.ExecuteAsync(null).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>Reads again which of the listed actions are pinned and hidden, and in edit mode how many removed ones have something saved, without asking the printer's agent.</summary>
    internal async Task RefreshPinsAsync()
    {
        if (LoadCommand.IsRunning)
        {
            _changedWhileLoading = true;
            return;
        }

        _ = RefreshRemovedAsync();
        var request = ++_pinsRequest;
        var savedChanges = _savedChanges;
        try
        {
            var saved = await _commands.GetPinnedPrinterActionsAsync(_printerId, CancellationToken.None);
            var hidden = await _commands.GetHiddenPrinterActionsAsync(_printerId, CancellationToken.None);

            // A newer request, load or save knows better than these answers.
            if (request != _pinsRequest || savedChanges != _savedChanges || LoadCommand.IsRunning)
            {
                return;
            }

            _pinnedIds = [.. saved.Resolve(Actions.Select(a => a.Action))];
            foreach (var item in Actions)
            {
                item.IsPinned = _pinnedIds.Contains(item.Action.Id);
                item.IsHidden = hidden.Contains(item.Action.Id);
            }

            Regroup();
        }
        catch (Exception ex)
        {
            // Nobody asked for this read, and the list shown is still usable.
            _logger.LogWarning(ex, "Failed to read the pinned actions of printer {PrinterId} again", _printerId);
        }
    }

    // Keeps the buttons when at most a toggle switched, so that keyboard focus and a drag survive a refresh.
    private void Show(List<string> listedIds, List<string> pinnedIds, List<PrinterActionItemViewModel> items)
    {
        var same = IsLoaded
            && listedIds.SequenceEqual(_listedIds, StringComparer.Ordinal)
            && pinnedIds.SequenceEqual(_pinnedIds, StringComparer.Ordinal)
            && items.Count == Actions.Count
            && items.Zip(Actions).All(pair => IsSameItem(pair.First, pair.Second));
        _listedIds = listedIds;
        _pinnedIds = pinnedIds;
        if (same)
        {
            foreach (var (read, shown) in items.Zip(Actions))
            {
                shown.IsOn = read.IsOn;
            }

            return;
        }

        foreach (var item in items)
        {
            var shown = Shown(item);
            item.IsRunning = shown.IsRunning;
            item.IsPaused = shown.IsPaused;
        }

        Actions.Clear();
        foreach (var item in items)
        {
            Actions.Add(item);
        }

        Regroup();
    }

    private static bool IsSameItem(PrinterActionItemViewModel a, PrinterActionItemViewModel b) =>
        a.Action.ConfirmationRevision == b.Action.ConfirmationRevision
        && LooksTheSame(a.Action, b.Action)
        && (a.Action.Id, a.Action.Kind, a.Action.Source, a.Action.Revision, a.Action.IsPinnedByDefault)
            == (b.Action.Id, b.Action.Kind, b.Action.Source, b.Action.Revision, b.Action.IsPinnedByDefault)
        && a.Action.Parameters.Count == b.Action.Parameters.Count
        && a.Action.Parameters.Zip(b.Action.Parameters).All(pair => IsSameParameter(pair.First, pair.Second))
        && (a.IsHidden, a.IsPinned, a.CanEdit, a.CanCustomize, a.IsCustomized, a.IsSetupOutdated)
            == (b.IsHidden, b.IsPinned, b.CanEdit, b.CanCustomize, b.IsCustomized, b.IsSetupOutdated);

    // The record compares its choices by reference.
    private static bool IsSameParameter(SettingField a, SettingField b) =>
        a with { Choices = null } == b with { Choices = null } && (a.Choices ?? []).SequenceEqual(b.Choices ?? [], StringComparer.Ordinal);

    private PrinterActionItemViewModel CreateItem(PrinterActionDescriptor action, bool hidden, bool pinned)
    {
        var item = new PrinterActionItemViewModel(action, RunAsync)
        {
            Owner = this,
            CanEdit = CanEditUserActions && action.Source == PrinterActionSource.UserDefined,
            CanCustomize = CanCustomizeActions && action.Source != PrinterActionSource.UserDefined,
            IsCustomized = _overrides.ContainsKey(action.Id),
            IsSetupOutdated = _overrides.GetValueOrDefault(action.Id) is { } change
                && (change.Danger is not null || change.AvailableStates is not null)
                && PrinterActionOverrideRules.IsOutdated(action, change),
            CanChangeVisibility = _permissions.CanManagePrinters,
            IsHidden = hidden,
            IsPinned = pinned,
        };
        Describe(item);
        return item;
    }

    private bool MayRun(PrinterActionDescriptor action) => _permissions.Has(PrinterActionPermissions.For(action.Danger));

    private void Describe(PrinterActionItemViewModel item)
    {
        if (item.NeedsSetup)
        {
            item.IsAvailable = false;
            var why = item.IsSetupOutdated ? "Its code changed since it was set up, so it needs setup again" : "Needs setup";
            item.UnavailableReason = item.CanCustomize
                ? $"{why}: right-click it and choose Customize to say when it may run."
                : $"{why}: someone who may customize actions has to say when it may run.";
            return;
        }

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
            var revision = action.ConfirmationRevision;
            if (!PrinterActionRules.IsConfirmationRevision(revision))
            {
                throw new ActionChangedException("Cannot verify this action. Refresh the list or update the app and agent.");
            }

            IReadOnlyDictionary<string, string> values = new Dictionary<string, string>();
            if (action.Parameters.Count > 0)
            {
                var dialog = new PrinterActionRunViewModel(
                    action, action.Danger >= PrinterActionDanger.Medium ? Warning(action) : null, action.Danger >= PrinterActionDanger.High);
                if (await AskForValues(ConfirmTitle(action, on), dialog) is not { } entered)
                {
                    return;
                }

                values = entered;
            }
            else if (action.Danger >= PrinterActionDanger.Medium && !await AskToConfirm(ConfirmTitle(action, on), Confirmation(action, on)))
            {
                return;
            }

            _logger.LogInformation("User ran action {ActionId} on printer {PrinterId}", action.Id, _printerId);
            await _commands.RunPrinterActionAsync(_printerId, new PrinterActionRun(action.Id, new Dictionary<string, string>(values), on)
            {
                ConfirmedRevision = revision,
            }, CancellationToken.None);
            if (on is not null)
            {
                item.IsOn = on;
                var shown = Shown(item);
                if (shown.Action.ConfirmationRevision == revision)
                {
                    shown.IsOn = on;
                }
            }
            else
            {
                _ = PauseAsync(item);
            }
        }
        catch (ActionChangedException ex)
        {
            Refresh();
            _notifications?.ShowError($"{action.Name} did not run", ex.Message);
        }
        catch (UnconfirmedCommandException ex)
        {
            _notifications?.ShowWarning($"{action.Name} was not confirmed", ex.Message);
            if (on is null)
            {
                _ = PauseAsync(item);
            }
        }
        catch (AppException ex)
        {
            _notifications?.ShowError($"{action.Name} did not run", ex.Message);
        }
        catch (Exception)
        {
            _logger.LogError("Failed to run action {ActionId} on printer {PrinterId}", action.Id, _printerId);
            _notifications?.ShowError($"{action.Name} did not run", "Something went wrong. Check the printer and try again.");
        }
        finally
        {
            item.IsRunning = false;
            Shown(item).IsRunning = false;
        }
    }

    private async Task PauseAsync(PrinterActionItemViewModel item)
    {
        item.IsPaused = true;
        Shown(item).IsPaused = true;
        await Task.Delay(PauseAfterRun, _timeProvider);
        item.IsPaused = false;
        Shown(item).IsPaused = false;
    }

    // The action as it is listed now: a load may have replaced its item since a command on it started.
    private PrinterActionItemViewModel Shown(PrinterActionItemViewModel item) =>
        Actions.FirstOrDefault(a => a.Action.Id == item.Action.Id) ?? item;

    [RelayCommand]
    private async Task NewUserAction()
    {
        if (CanEditUserActions && await AskToEdit("New action", new UserActionEditorViewModel(_printerId, _commands, logger: _logger, shared: IsSharedWorkspace)) is { } saved)
        {
            await ReloadUntilAsync(() => Shows(saved));
        }
    }

    [RelayCommand]
    private async Task EditUserAction(PrinterActionItemViewModel item)
    {
        if (!item.CanEdit)
        {
            return;
        }

        try
        {
            var saved = (await _commands.GetUserPrinterActionsAsync(_printerId, CancellationToken.None))
                .FirstOrDefault(a => UserPrinterActionRules.ActionIdOf(a.Id) == item.Action.Id);
            if (saved is null)
            {
                _notifications?.ShowError("The action cannot be edited", "It was removed. Its list is read again.");
                await LoadCommand.ExecuteAsync(null);
            }
            else if (await AskToEdit($"Edit {saved.Name}", new UserActionEditorViewModel(_printerId, _commands, saved, _logger, IsSharedWorkspace)) is { } changed)
            {
                await ReloadUntilAsync(() => Shows(changed));
            }
        }
        catch (AppException ex)
        {
            _notifications?.ShowError("The action cannot be edited", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read the actions of printer {PrinterId}", _printerId);
            _notifications?.ShowError("The action cannot be edited", "Something went wrong. Try again.");
        }
    }

    [RelayCommand]
    private async Task DeleteUserAction(PrinterActionItemViewModel item)
    {
        if (!item.CanEdit || !await AskToConfirm($"Delete {item.Name}?", new ConfirmViewModel("The action is removed from this printer.", "Delete")))
        {
            return;
        }

        try
        {
            var id = Guid.ParseExact(item.Action.Id[UserPrinterActionRules.IdPrefix.Length..], "N");
            await _commands.DeleteUserPrinterActionAsync(_printerId, id, CancellationToken.None);
            await ReloadUntilAsync(() => Actions.All(a => a.Action.Id != item.Action.Id));
        }
        catch (AppException ex)
        {
            _notifications?.ShowError($"{item.Name} was not deleted", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete action {ActionId} of printer {PrinterId}", item.Action.Id, _printerId);
            _notifications?.ShowError($"{item.Name} was not deleted", "Something went wrong. Try again.");
        }
    }

    [RelayCommand]
    private async Task CustomizeAction(PrinterActionItemViewModel item)
    {
        if (!item.CanCustomize)
        {
            return;
        }

        var before = item.Action;
        var saved = _overrides.GetValueOrDefault(before.Id);
        var dialog = new PrinterActionCustomizeViewModel(_printerId, _commands, before, saved, _logger, IsSharedWorkspace);
        if (await AskToCustomize($"Customize {item.Name}", dialog) is not { } change || SameChange(change, saved))
        {
            return;
        }

        // Without an earlier change the listed action is the printer's own, so the result is known: when it looks as
        // before there is nothing to wait for.
        if (saved is null && LooksTheSame(PrinterActionOverrideRules.Apply(before, change), before))
        {
            return;
        }

        // The listed action is the agent's, which shows the change a moment later; one that the user may no longer run is gone.
        await ReloadUntilAsync(() => Actions.FirstOrDefault(a => a.Action.Id == before.Id) is not { } now || !LooksTheSame(now.Action, before));
    }

    /// <summary>Puts a dragged action just before or after another of its group, as it was dropped.</summary>
    [RelayCommand(CanExecute = nameof(CanDrop))]
    private Task DropAction(PrinterActionDrop drop)
    {
        var shown = GroupOf(drop.Action);
        var at = shown.IndexOf(drop.Target);
        if (at < 0 || !CanDrop(drop))
        {
            return Task.CompletedTask;
        }

        // Where the target is once the dragged action has left its place.
        var position = at + (drop.After ? 1 : 0) - (shown.IndexOf(drop.Action) < at ? 1 : 0);
        return MoveAsync(drop.Action, position);
    }

    /// <summary>Whether an action may be dropped there: in edit mode, on another action of its own group.</summary>
    public bool CanDrop(PrinterActionDrop? drop) =>
        drop is not null && !IsMoving && IsEditing && drop.Action.CanChangeVisibility && !ReferenceEquals(drop.Action, drop.Target)
        && GroupOf(drop.Action).Contains(drop.Target);

    private List<PrinterActionItemViewModel> GroupOf(PrinterActionItemViewModel item) =>
        Groups.FirstOrDefault(g => g.Items.Contains(item))?.Items.ToList() ?? [];

    // Puts the action at a place of its group as shown. A pinned one moves among the pins. Any other saves the whole order
    // of every action the printer listed: one that never had a place would follow the ordered ones and jump.
    private async Task MoveAsync(PrinterActionItemViewModel item, int position)
    {
        var shown = GroupOf(item);
        var index = shown.IndexOf(item);
        if (IsMoving || !item.CanChangeVisibility || index < 0 || position < 0 || position >= shown.Count || position == index)
        {
            return;
        }

        var others = shown.Where(a => !ReferenceEquals(a, item)).ToList();
        if (item.IsPinned)
        {
            await SavePinsAsync(item, pins => Place(pins, item, others, position) ?? pins, "moved");
            return;
        }

        if (Place(_listedIds, item, others, position) is not { } order)
        {
            return;
        }

        IsMoving = true;
        try
        {
            await _commands.SetPrinterActionOrderAsync(_printerId, order, CancellationToken.None);
            _savedChanges++;
            _listedIds = order;
            var positions = order.Select((id, i) => (id, i)).ToDictionary(p => p.id, p => p.i, StringComparer.Ordinal);
            var arranged = Actions.OrderBy(x => positions.GetValueOrDefault(x.Action.Id, int.MaxValue)).ToList();
            Actions.Clear();
            foreach (var action in arranged)
            {
                Actions.Add(action);
            }

            Regroup();
        }
        catch (AppException ex)
        {
            _notifications?.ShowError($"{item.Name} was not moved", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to order the actions of printer {PrinterId}", _printerId);
            _notifications?.ShowError($"{item.Name} was not moved", "Something went wrong. Try again.");
        }
        finally
        {
            IsMoving = false;
        }
    }

    // Taken out of the full order, the action goes before the shown one now at that place, or after the group's last. Null
    // when the order does not list them both.
    private static List<string>? Place(
        IReadOnlyList<string> ids, PrinterActionItemViewModel item, List<PrinterActionItemViewModel> others, int position)
    {
        var order = ids.Where(id => id != item.Action.Id).ToList();
        var before = position < others.Count;
        var anchor = order.IndexOf((before ? others[position] : others[^1]).Action.Id);
        if (anchor < 0 || order.Count == ids.Count)
        {
            return null;
        }

        order.Insert(before ? anchor : anchor + 1, item.Action.Id);
        return order;
    }

    private static bool SameChange(PrinterActionOverride change, PrinterActionOverride? saved) =>
        saved is null
            ? PrinterActionOverrideRules.IsEmpty(change)
            : change with { AvailableStates = null } == saved with { AvailableStates = null }
              && (change.AvailableStates ?? []).SequenceEqual(saved.AvailableStates ?? []);

    private static bool LooksTheSame(PrinterActionDescriptor a, PrinterActionDescriptor b) =>
        (a.Name, a.Description, a.Icon, a.Color, a.Danger) == (b.Name, b.Description, b.Icon, b.Color, b.Danger)
        && a.AvailableStates.SequenceEqual(b.AvailableStates);

    /// <summary>Waits between reads of the list after a change; replaced in tests.</summary>
    internal Func<TimeSpan, Task> Delay { get; set; } = Task.Delay;

    // The agent gets a saved change through the backend's outbox, a moment after the save returns, so the list is read
    // until it shows the change, for a few seconds at most; the next load (the page reopening) shows it in any case.
    private async Task ReloadUntilAsync(Func<bool> changed)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (attempt > 0)
            {
                await Delay(TimeSpan.FromMilliseconds(300));
            }

            await LoadCommand.ExecuteAsync(null);
            if (HasLoadError || changed())
            {
                return;
            }
        }
    }

    // Everything the card shows of the action is compared, so that a change to its states or danger alone is waited for
    // too; one the user may no longer run is shown once it is gone from the list.
    private bool Shows(UserPrinterAction saved)
    {
        var expected = UserPrinterActionRules.ToDescriptor(saved);
        var listed = Actions.FirstOrDefault(a => a.Action.Id == expected.Id)?.Action;
        return MayRun(expected)
            ? listed is not null && LooksTheSame(listed, expected) && listed.Parameters.Count == expected.Parameters.Count
            : listed is null;
    }

    private static string Warning(PrinterActionDescriptor action) => action.Danger >= PrinterActionDanger.High
        ? "This action is marked dangerous. It can damage the printer or the print, or hurt someone nearby. Run it only when that is safe."
        : "It can heat or move the printer. Make sure nothing is in the way.";

    private string ConfirmTitle(PrinterActionDescriptor action, bool? on)
    {
        var what = PrinterName is { } printer ? $"{action.Name} on {printer()}" : action.Name;
        return on switch
        {
            true => $"Turn on {what}?",
            false => $"Turn off {what}?",
            null => $"Run {what}?",
        };
    }

    // A dangerous action's warning is shown as one, apart from what the action does; another's follows it as text.
    private static ConfirmViewModel Confirmation(PrinterActionDescriptor action, bool? on)
    {
        var what = action.Description ?? (action.Source == PrinterActionSource.Discovered
            ? "This is a macro on the printer. OctaGrid cannot tell what it does."
            : null);
        var warning = Warning(action);
        if (action.Danger >= PrinterActionDanger.High)
        {
            return new ConfirmViewModel(what ?? string.Empty, ConfirmText(on), warning);
        }

        return new ConfirmViewModel(what is null ? warning : $"{what}{Environment.NewLine}{Environment.NewLine}{warning}", ConfirmText(on));
    }

    private static string ConfirmText(bool? on) => on switch
    {
        true => "Turn on",
        false => "Turn off",
        null => "Run",
    };

    private async Task<IReadOnlyDictionary<string, string>?> ShowRunDialogAsync(string title, PrinterActionRunViewModel dialog) =>
        await this.ShowOverlayDialogAsync(title, dialog);

    private async Task<UserPrinterAction?> ShowEditorAsync(string title, UserActionEditorViewModel editor) =>
        await this.ShowOverlayDialogAsync(title, editor);

    private async Task<PrinterActionOverride?> ShowCustomizeAsync(string title, PrinterActionCustomizeViewModel dialog) =>
        await this.ShowOverlayDialogAsync(title, dialog);

    private async Task<bool> ShowConfirmAsync(string title, ConfirmViewModel confirm) =>
        await this.ShowOverlayDialogAsync(title, confirm) == true;
}
