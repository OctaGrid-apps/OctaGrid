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
/// What a printer can do on request (a light, a Klipper macro), for its page. Only the actions the user may run are
/// listed; the backend checks again. An action outside its printer states stays listed but disabled, and every action
/// that can change what the printer does is confirmed first; one with parameters asks for its values in the same step.
/// <para>
/// With Expert mode on, a user who may send commands also writes the printer's own actions here (G-code the printer's
/// console takes), when its connector takes console commands.
/// </para>
/// <para>
/// With Expert mode on, a user who may send commands also changes how the connector offers an action (its look, danger
/// and states) from the action's context menu. The agent applies the change, so a changed danger decides who may run it.
/// </para>
/// <para>
/// The actions are grouped by where they come from. A user who may manage the printer arranges them in edit mode
/// (<see cref="IsEditing" />): hidden actions are listed too, marked, an action is dragged to another place in its group,
/// and none runs. Hiding and showing again are in an action's context menu. Hiding only
/// changes what is shown: the printer still runs a hidden action.
/// </para>
/// </summary>
public partial class PrinterActionsViewModel : ViewModelBase, IDialogParticipant
{
    private readonly IPrinterCommandsClient _commands;
    private readonly ILogger<PrinterActionsViewModel> _logger;
    private readonly INotificationService? _notifications;
    private readonly WorkspacePermissions _permissions;
    private readonly Guid _printerId;
    private UniversalPrinterState _state = UniversalPrinterState.Offline;
    private IReadOnlyDictionary<string, PrinterActionOverride> _overrides = new Dictionary<string, PrinterActionOverride>();

    public PrinterActionsViewModel(
        Guid printerId,
        IPrinterCommandsClient commands,
        WorkspacePermissions? permissions = null,
        ILogger<PrinterActionsViewModel>? logger = null,
        INotificationService? notifications = null,
        bool supportsCommands = false)
    {
        _printerId = printerId;
        SupportsCommands = supportsCommands;
        _commands = commands;
        _permissions = permissions ?? WorkspacePermissions.Unrestricted;
        _logger = logger ?? NullLogger<PrinterActionsViewModel>.Instance;
        _notifications = notifications;
        AskToConfirm = ShowConfirmAsync;
        AskForValues = ShowRunDialogAsync;
        AskToEdit = ShowEditorAsync;
        AskToCustomize = ShowCustomizeAsync;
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

    /// <summary>True when the printer's connector takes console commands, which its own actions are sent as.</summary>
    public bool SupportsCommands { get; }

    /// <summary>Whether the user turned Expert mode on; set by the page, which follows the setting.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditUserActions), nameof(CanCustomizeActions))]
    public partial bool IsExpertMode { get; set; }

    /// <summary>The user may write the printer's own actions here: Expert mode, the permission and a console that takes commands.</summary>
    public bool CanEditUserActions => SupportsCommands && IsExpertMode && _permissions.CanSendCommands;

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
    public partial bool IsEditing { get; set; }

    partial void OnIsEditingChanged(bool value) => Regroup();

    /// <summary>The listed actions, grouped by where they come from; a group with nothing to list is left out.</summary>
    public ObservableCollection<PrinterActionGroupViewModel> Groups { get; } = [];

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

        foreach (var source in GroupOrder)
        {
            var items = Actions.Where(a => a.Action.Source == source && (editing || !a.IsHidden)).ToList();
            if (items.Count > 0)
            {
                Groups.Add(new PrinterActionGroupViewModel(source, items));
            }
        }

        HiddenCount = Actions.Count(a => a.IsHidden);
        OnPropertyChanged(nameof(AllHidden));
    }

    [RelayCommand]
    private Task HideAction(PrinterActionItemViewModel item) => SetHiddenAsync(item, true);

    [RelayCommand]
    private Task UnhideAction(PrinterActionItemViewModel item) => SetHiddenAsync(item, false);

    private async Task SetHiddenAsync(PrinterActionItemViewModel item, bool hidden)
    {
        if (!item.CanChangeVisibility || item.IsHidden == hidden)
        {
            return;
        }

        try
        {
            await _commands.SetPrinterActionHiddenAsync(_printerId, item.Action.Id, hidden, CancellationToken.None);
            item.IsHidden = hidden;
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

    /// <summary>Asks the user to confirm: title, question, text of the confirm button. Replaced in tests.</summary>
    internal Func<string, ConfirmViewModel, Task<bool>> AskToConfirm { get; set; }

    public ObservableCollection<PrinterActionItemViewModel> Actions { get; } = [];

    // Every action the printer listed, also those the user may not run: a saved order lists them all.
    private List<string> _listedIds = [];

    /// <summary>A move is being saved; the next waits for it, so that it starts from the saved order.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DropActionCommand))]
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
            var hidden = (await _commands.GetHiddenPrinterActionsAsync(_printerId, cancellationToken)).ToHashSet(StringComparer.Ordinal);
            _overrides = (await _commands.GetPrinterActionOverridesAsync(_printerId, cancellationToken))
                .GroupBy(o => o.ActionId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
            _listedIds = actions.Select(a => a.Id).ToList();
            Actions.Clear();
            foreach (var action in actions.Where(MayRun))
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
                    IsHidden = hidden.Contains(action.Id),
                };
                Describe(item);
                Actions.Add(item);
            }

            Regroup();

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
            await _commands.RunPrinterActionAsync(_printerId, new PrinterActionRun(action.Id, values, on), CancellationToken.None);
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

    // Puts the action at a place of its group as shown, and saves the whole order of every action the printer listed: an
    // action the order does not list would follow the listed ones and jump, and its changes are forgotten.
    private async Task MoveAsync(PrinterActionItemViewModel item, int position)
    {
        var shown = GroupOf(item);
        var index = shown.IndexOf(item);
        if (IsMoving || !item.CanChangeVisibility || index < 0 || position < 0 || position >= shown.Count || position == index)
        {
            return;
        }

        // Taken out of the full order, it goes before the shown action now at that place, or after the group's last.
        var others = shown.Where(a => !ReferenceEquals(a, item)).ToList();
        var order = _listedIds.Where(id => id != item.Action.Id).ToList();
        var before = position < others.Count;
        var anchor = order.IndexOf((before ? others[position] : others[^1]).Action.Id);
        if (anchor < 0 || !_listedIds.Contains(item.Action.Id))
        {
            return;
        }

        order.Insert(before ? anchor : anchor + 1, item.Action.Id);
        IsMoving = true;
        try
        {
            await _commands.SetPrinterActionOrderAsync(_printerId, order, CancellationToken.None);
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

    private static bool SameChange(PrinterActionOverride change, PrinterActionOverride? saved) =>
        saved is null
            ? PrinterActionOverrideRules.IsEmpty(change)
            : change with { AvailableStates = null } == saved with { AvailableStates = null }
              && (change.AvailableStates ?? []).SequenceEqual(saved.AvailableStates ?? []);

    private static bool LooksTheSame(PrinterActionDescriptor a, PrinterActionDescriptor b) =>
        (a.Name, a.Description, a.Icon, a.Color, a.Danger) == (b.Name, b.Description, b.Icon, b.Color, b.Danger)
        && a.AvailableStates.SequenceEqual(b.AvailableStates);

    /// <summary>Waits between reads of the list after a change; replaced in tests.</summary>
    internal Func<TimeSpan, Task> Delay { get; set; } = d => Task.Delay(d);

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

    private static string ConfirmTitle(PrinterActionDescriptor action, bool? on) => on switch
    {
        true => $"Turn on {action.Name}?",
        false => $"Turn off {action.Name}?",
        null => $"Run {action.Name}?",
    };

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
