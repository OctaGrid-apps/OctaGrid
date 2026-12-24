using OctaGrid.Data.Events;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Data.Models;

/// <summary>
/// The root of the printer aggregate: its configuration, its encrypted secrets and its status. Refers to its workspace
/// and agent by id; both are aggregates of their own.
/// </summary>
public sealed class Printer : Entity
{
    // For EF.
    private Printer()
    {
    }

    public string Name { get; private set; } = string.Empty;
    public Guid WorkspaceId { get; private set; }

    /// <summary>The agent that connects to the printer; null until one is assigned.</summary>
    public Guid? AgentId { get; private set; }

    public string? ReportedModel { get; private set; }
    public bool Enabled { get; private set; }
    public string ConnectorId { get; private set; } = string.Empty;
    public Dictionary<string, string> Settings { get; private set; } = [];

    /// <summary>
    /// The secrets, encrypted with the printer's id as the context, so they cannot be moved to another printer. The
    /// printer never sees them in plain text: a service encrypts and decrypts them.
    /// </summary>
    public string? ProtectedSecrets { get; private set; }

    public PrinterStatus? Status { get; private set; }

    /// <summary>The most actions a user can write for one printer.</summary>
    public const int MaxUserActions = 50;

    private readonly List<PrinterUserAction> _userActions = [];

    /// <summary>The actions users wrote for this printer, in their order.</summary>
    public IReadOnlyList<PrinterUserAction> UserActions => _userActions;

    /// <summary>The most actions one printer can hide.</summary>
    public const int MaxHiddenActions = 200;

    private List<string> _hiddenActionIds = [];

    /// <summary>
    /// The ids of the printer's actions that are not shown, its own and its connector's. An id the printer no longer
    /// offers is harmless; it is forgotten like any change of a missing action (<see cref="CountMissingActionsDay"/>).
    /// </summary>
    public IReadOnlyList<string> HiddenActionIds => _hiddenActionIds;

    /// <summary>The most actions one printer can have pinned.</summary>
    public const int MaxPinnedActions = 200;

    private List<string> _pinnedActionIds = [];
    private List<string> _unpinnedActionIds = [];

    /// <summary>
    /// The ids of the actions users pinned, the printer's own and its connector's, in the order users put them. The ones its
    /// connector pins by default are pinned too, unless they are in <see cref="UnpinnedActionIds"/>. An id the printer no
    /// longer offers is harmless; it is forgotten like any change of a missing action (<see cref="CountMissingActionsDay"/>).
    /// </summary>
    public IReadOnlyList<string> PinnedActionIds => _pinnedActionIds;

    /// <summary>The ids of the actions the printer's connector pins by default that users unpinned.</summary>
    public IReadOnlyList<string> UnpinnedActionIds => _unpinnedActionIds;

    /// <summary>The most actions of one printer users may change.</summary>
    public const int MaxActionCustomizations = 200;

    private List<PrinterActionCustomization> _actionCustomizations = [];

    /// <summary>What users changed about the printer's actions, one entry per action.</summary>
    public IReadOnlyList<PrinterActionCustomization> ActionCustomizations => _actionCustomizations;

    /// <summary>The most action ids the printer's action order may list.</summary>
    public const int MaxActionOrder = 1000;

    private List<string> _actionOrder = [];

    /// <summary>
    /// Action ids in the order users put them; the actions it does not list follow in the order the printer offers them.
    /// An id the printer no longer offers is harmless; it is forgotten like any change of a missing action
    /// (<see cref="CountMissingActionsDay"/>).
    /// </summary>
    public IReadOnlyList<string> ActionOrder => _actionOrder;

    /// <summary>
    /// Creates a printer without secrets, assigned to <paramref name="agent"/> when one is given.
    /// Its id is set here, not on save, because the secrets are encrypted for it before the first save.
    /// </summary>
    /// <exception cref="ValidationException">The agent is in another workspace.</exception>
    public static Printer Create(
        Guid workspaceId,
        string name,
        string connectorId,
        IReadOnlyDictionary<string, string> settings,
        bool enabled,
        Agent? agent = null)
    {
        var printer = new Printer
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspaceId,
            Name = name,
            ConnectorId = connectorId,
            Settings = [with(settings)],
            Enabled = enabled,
            Status = new PrinterStatus(),
        };

        if (agent is not null)
        {
            printer.EnsureSameWorkspace(agent);
            printer.AgentId = agent.Id;
        }

        printer.Raise(new PrinterAdded(printer.Id, workspaceId, printer.AgentId));
        return printer;
    }

    public void Rename(string name)
    {
        if (string.Equals(Name, name, StringComparison.Ordinal))
        {
            return;
        }

        Name = name;
        RaiseChanged();
    }

    /// <summary>
    /// Changes the configuration. Saved secrets belong to the connector they were entered for, so another connector
    /// starts without them.
    /// </summary>
    public void Reconfigure(string name, string connectorId, IReadOnlyDictionary<string, string> settings, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var connectorChanged = !string.Equals(ConnectorId, connectorId, StringComparison.OrdinalIgnoreCase);
        var changed = !string.Equals(Name, name, StringComparison.Ordinal)
            || !string.Equals(ConnectorId, connectorId, StringComparison.Ordinal)
            || !SameSettings(settings)
            || Enabled != enabled;
        if (!changed)
        {
            return;
        }

        if (connectorChanged)
        {
            ProtectedSecrets = null;
        }

        Name = name;
        ConnectorId = connectorId;
        Settings = [with(settings)];
        Enabled = enabled;
        RaiseChanged();
    }

    /// <returns>Whether the state changed.</returns>
    public bool SetEnabled(bool enabled)
    {
        if (Enabled == enabled)
        {
            return false;
        }

        Enabled = enabled;
        RaiseChanged();
        return true;
    }

    /// <summary>Hands the printer to an agent of its own workspace.</summary>
    /// <exception cref="ValidationException">The agent is in another workspace.</exception>
    public void AssignTo(Agent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        EnsureSameWorkspace(agent);
        ChangeAgent(agent.Id);
    }

    /// <summary>Takes the printer away from its agent; it waits for another one.</summary>
    public void Unassign() => ChangeAgent(null);

    /// <summary>
    /// Records that the printer is being removed. Call before removing it from the context,
    /// so the removal is saved with its <see cref="PrinterRemoved"/> event.
    /// </summary>
    public void Remove() => Raise(new PrinterRemoved(Id, WorkspaceId, AgentId));

    /// <summary>
    /// Records a state reported by the printer's agent. A report older than the stored state is ignored,
    /// because reports can arrive out of order.
    /// </summary>
    /// <returns>True when the state was recorded.</returns>
    public bool ObserveState(UniversalPrinterState state, DateTimeOffset observedAt)
    {
        Status ??= new PrinterStatus();
        return Status.Observe(state, observedAt);
    }

    /// <summary>
    /// Adds an action (<paramref name="id"/> is <see cref="Guid.Empty"/>) or replaces the one with that id. The caller
    /// has checked what it contains.
    /// </summary>
    /// <returns>The saved action.</returns>
    /// <exception cref="NotFoundException">The printer has no action with that id.</exception>
    /// <exception cref="ValidationException">The printer already has <see cref="MaxUserActions"/> actions.</exception>
    public PrinterUserAction SaveUserAction(
        Guid id,
        string name,
        string? description,
        string? icon,
        string? color,
        string gcode,
        PrinterActionDanger danger,
        IReadOnlyList<UniversalPrinterState> availableStates,
        IReadOnlyList<SettingField> parameters,
        IReadOnlyList<PrinterUserActionChoice> choiceValues)
    {
        PrinterUserAction action;
        if (id == Guid.Empty)
        {
            if (_userActions.Count >= MaxUserActions)
            {
                throw new ValidationException("Actions", $"A printer can have at most {MaxUserActions} actions of its own.");
            }

            action = new PrinterUserAction(Guid.CreateVersion7()) { Position = _userActions.Count };
            _userActions.Add(action);
        }
        else
        {
            action = _userActions.Find(a => a.Id == id) ?? throw new NotFoundException("The action was not found.");
        }

        action.Set(name, description, icon, color, gcode, danger, availableStates, parameters, choiceValues);
        RaiseChanged();
        return action;
    }

    /// <summary>Removes an action the printer has, with its place among the hidden, pinned, changed and ordered ones; the others keep their order.</summary>
    /// <param name="id">The action's id.</param>
    /// <param name="actionId">The id under which the agent offers it, as hidden.</param>
    /// <exception cref="NotFoundException">The printer has no action with that id.</exception>
    public void RemoveUserAction(Guid id, string actionId)
    {
        var action = _userActions.Find(a => a.Id == id) ?? throw new NotFoundException("The action was not found.");
        _userActions.Remove(action);
        _hiddenActionIds = _hiddenActionIds.Where(h => !string.Equals(h, actionId, StringComparison.Ordinal)).ToList();
        _pinnedActionIds = _pinnedActionIds.Where(p => !string.Equals(p, actionId, StringComparison.Ordinal)).ToList();
        _unpinnedActionIds = _unpinnedActionIds.Where(p => !string.Equals(p, actionId, StringComparison.Ordinal)).ToList();
        _actionCustomizations = _actionCustomizations.Where(c => !string.Equals(c.ActionId, actionId, StringComparison.Ordinal)).ToList();
        _actionOrder = _actionOrder.Where(o => !string.Equals(o, actionId, StringComparison.Ordinal)).ToList();
        for (var i = 0; i < _userActions.Count; i++)
        {
            _userActions[i].Position = i;
        }

        RaiseChanged();
    }

    /// <summary>Hides one of the printer's actions from everyone, or shows it again. Doing what is already so changes nothing.</summary>
    /// <param name="actionId">The id under which the printer offers the action.</param>
    /// <param name="hidden">True to hide it.</param>
    /// <exception cref="ValidationException">The id is empty or too long, or the printer hides as many actions as it may.</exception>
    public void SetActionHidden(string actionId, bool hidden)
    {
        if (string.IsNullOrWhiteSpace(actionId) || actionId.Length > PrinterActionRules.MaxIdLength)
        {
            throw new ValidationException("actionId", $"An action id has 1 to {PrinterActionRules.MaxIdLength} characters.");
        }

        var isHidden = _hiddenActionIds.Contains(actionId, StringComparer.Ordinal);
        if (isHidden == hidden)
        {
            return;
        }

        if (hidden && _hiddenActionIds.Count >= MaxHiddenActions)
        {
            throw new ValidationException("actionId", $"A printer can hide at most {MaxHiddenActions} actions.");
        }

        // A new list, so that EF sees the column change.
        _hiddenActionIds = hidden
            ? [.. _hiddenActionIds, actionId]
            : _hiddenActionIds.Where(h => !string.Equals(h, actionId, StringComparison.Ordinal)).ToList();
        RaiseChanged();
    }

    /// <summary>
    /// Pins these actions, in this order, in place of the ones pinned before. The connector's defaults stay pinned except
    /// those in <paramref name="unpinnedIds"/>. The caller has checked the ids.
    /// </summary>
    /// <param name="actionIds">The ids under which the printer offers the actions, first to last.</param>
    /// <param name="unpinnedIds">The ids of the actions pinned by default that users unpinned.</param>
    /// <exception cref="ValidationException">There are more than <see cref="MaxPinnedActions"/> of either.</exception>
    public void PinActions(IReadOnlyList<string> actionIds, IReadOnlyList<string> unpinnedIds)
    {
        ArgumentNullException.ThrowIfNull(actionIds);
        ArgumentNullException.ThrowIfNull(unpinnedIds);
        if (actionIds.Count > MaxPinnedActions || unpinnedIds.Count > MaxPinnedActions)
        {
            throw new ValidationException("actionIds", $"A printer can have at most {MaxPinnedActions} pinned and {MaxPinnedActions} unpinned actions.");
        }

        if (_pinnedActionIds.SequenceEqual(actionIds, StringComparer.Ordinal)
            && _unpinnedActionIds.SequenceEqual(unpinnedIds, StringComparer.Ordinal))
        {
            return;
        }

        // New lists, so that EF sees the columns change.
        _pinnedActionIds = [.. actionIds];
        _unpinnedActionIds = [.. unpinnedIds];
        RaiseChanged();
    }

    /// <summary>
    /// Saves what users changed about one of the printer's actions, replacing an earlier change of it. The caller has
    /// checked what it contains.
    /// </summary>
    /// <exception cref="ValidationException">The printer already has <see cref="MaxActionCustomizations"/> changed actions.</exception>
    public void CustomizeAction(PrinterActionCustomization customization)
    {
        ArgumentNullException.ThrowIfNull(customization);
        var others = _actionCustomizations.Where(c => !string.Equals(c.ActionId, customization.ActionId, StringComparison.Ordinal)).ToList();
        if (others.Count >= MaxActionCustomizations)
        {
            throw new ValidationException("actionId", $"A printer can have at most {MaxActionCustomizations} changed actions.");
        }

        // A new list, so that EF sees the column change.
        _actionCustomizations = [.. others, customization];
        RaiseChanged();
    }

    /// <summary>Forgets what users changed about one of the printer's actions, so it is as its connector says. Nothing to forget changes nothing.</summary>
    /// <param name="actionId">The id under which the printer offers the action.</param>
    public void ResetAction(string actionId)
    {
        var kept = _actionCustomizations.Where(c => !string.Equals(c.ActionId, actionId, StringComparison.Ordinal)).ToList();
        if (kept.Count == _actionCustomizations.Count)
        {
            return;
        }

        _actionCustomizations = kept;
        RaiseChanged();
    }

    /// <summary>
    /// Puts the actions the printer lists now in this order. A printer that is off or still reading its macros lists fewer
    /// actions than it has, so an action left out keeps its place among those that did not move, what users changed about
    /// it and whether they hid it. One that is really gone is forgotten later (<see cref="CountMissingActionsDay"/>). When
    /// the order would exceed <see cref="MaxActionOrder"/>, the last of the actions left out lose their place, and only that.
    /// The caller has checked the ids.
    /// </summary>
    /// <param name="actionIds">The ids of the actions the printer lists, first to last.</param>
    /// <exception cref="ValidationException">The order lists more than <see cref="MaxActionOrder"/> actions.</exception>
    public void OrderActions(IReadOnlyList<string> actionIds)
    {
        ArgumentNullException.ThrowIfNull(actionIds);
        if (actionIds.Count > MaxActionOrder)
        {
            throw new ValidationException("actionIds", $"An order can list at most {MaxActionOrder} actions.");
        }

        var order = MergeOrder(actionIds);
        if (_actionOrder.SequenceEqual(order, StringComparer.Ordinal))
        {
            return;
        }

        _actionOrder = order;
        RaiseChanged();
    }

    // Only the actions that count as moved change place. The others, and the ones left out, stay in the order they had. A
    // moved or new action goes just before the listed one that follows it, or last.
    private List<string> MergeOrder(IReadOnlyList<string> actionIds)
    {
        var listed = actionIds.ToHashSet(StringComparer.Ordinal);
        var kept = _actionOrder.Where(id => !listed.Contains(id)).Take(MaxActionOrder - actionIds.Count).ToHashSet(StringComparer.Ordinal);
        var unmoved = UnmovedIn(actionIds);
        var next = new Queue<string>(actionIds);
        var order = new List<string>();
        foreach (var id in _actionOrder)
        {
            if (kept.Contains(id))
            {
                order.Add(id);
            }
            else if (unmoved.Contains(id))
            {
                string placed;
                do
                {
                    placed = next.Dequeue();
                    order.Add(placed);
                }
                while (!string.Equals(placed, id, StringComparison.Ordinal));
            }
        }

        order.AddRange(next);
        return order;
    }

    // The most actions that follow each other in the new order as they did in the saved one (the longest increasing
    // subsequence of their saved places), so that an action dragged past several others is the only one that counts as moved.
    // When two neighbours swap, the order does not tell which one was dragged; the one that was first counts as moved, so
    // the actions left out between them end up before both.
    private HashSet<string> UnmovedIn(IReadOnlyList<string> actionIds)
    {
        var places = _actionOrder.Select((id, place) => (id, place)).ToDictionary(p => p.id, p => p.place, StringComparer.Ordinal);
        var saved = actionIds.Where(places.ContainsKey).ToList();
        var lengths = new int[saved.Count];
        var previous = new int[saved.Count];
        var last = -1;
        for (var i = 0; i < saved.Count; i++)
        {
            lengths[i] = 1;
            previous[i] = -1;
            for (var j = 0; j < i; j++)
            {
                if (places[saved[j]] < places[saved[i]] && lengths[j] >= lengths[i])
                {
                    lengths[i] = lengths[j] + 1;
                    previous[i] = j;
                }
            }

            if (last < 0 || lengths[i] > lengths[last])
            {
                last = i;
            }
        }

        var unmoved = new HashSet<string>(StringComparer.Ordinal);
        for (var i = last; i >= 0; i = previous[i])
        {
            unmoved.Add(saved[i]);
        }

        return unmoved;
    }

    /// <summary>
    /// On how many days the printer may be online without offering an action before what users changed about it (its
    /// customization, whether it is hidden or pinned, its place in the order) is forgotten: a renamed or removed macro.
    /// </summary>
    public const int DaysBeforeMissingActionIsForgotten = 30;

    /// <summary>
    /// Notes which of the actions users changed the printer offers, as its agent listed them. The ones it leaves out
    /// start to be counted (<see cref="CountMissingActionsDay"/>); the ones it offers again stop. Changes only the
    /// status, so the printer's <see cref="Entity.Version"/> stays.
    /// </summary>
    /// <param name="offered">Every action id the printer offers: its connector's and the ones users wrote.</param>
    /// <returns>Whether the status changed.</returns>
    public bool ObserveOfferedActions(IReadOnlyCollection<string> offered)
    {
        ArgumentNullException.ThrowIfNull(offered);
        Status ??= new PrinterStatus();
        var offeredIds = offered.ToHashSet(StringComparer.Ordinal);
        var counted = Status.MissingActions.ToDictionary(a => a.ActionId, StringComparer.Ordinal);
        var missing = ChangedActionIds()
            .Where(id => !offeredIds.Contains(id))
            .Select(id => counted.GetValueOrDefault(id) ?? new PrinterActionAbsence(id, 0, null))
            .ToList();
        if (missing.SequenceEqual(Status.MissingActions))
        {
            return false;
        }

        Status.SetMissingActions(missing);
        return true;
    }

    /// <summary>
    /// Counts <paramref name="today"/> for the actions the printer leaves out, once a day, and forgets what users changed
    /// about those left out on <see cref="DaysBeforeMissingActionIsForgotten"/> days. Call it only while the printer is
    /// online, so a printer that is off forgets nothing.
    /// </summary>
    /// <param name="today">The day, in UTC.</param>
    /// <param name="offered">Ids in the current complete inventory. Restored actions stop counting immediately.</param>
    /// <returns>Whether anything changed.</returns>
    public bool CountMissingActionsDay(DateOnly today, IReadOnlySet<string> offered)
    {
        if (Status is not { HasMissingActions: true } status)
        {
            return false;
        }

        var changed = ChangedActionIds().ToHashSet(StringComparer.Ordinal);
        var counted = status.MissingActions
            .Where(a => changed.Contains(a.ActionId) && !offered.Contains(a.ActionId))
            .Select(a => a.CountedOn == today ? a : a with { Days = a.Days + 1, CountedOn = today })
            .ToList();
        var forgotten = counted
            .Where(a => a.Days >= DaysBeforeMissingActionIsForgotten)
            .Select(a => a.ActionId)
            .ToHashSet(StringComparer.Ordinal);
        var kept = counted.Where(a => !forgotten.Contains(a.ActionId)).ToList();
        var statusChanged = !kept.SequenceEqual(status.MissingActions);
        if (statusChanged)
        {
            status.SetMissingActions(kept);
        }

        if (forgotten.Count == 0)
        {
            return statusChanged;
        }

        ForgetActions(forgotten);
        return true;
    }

    /// <summary>
    /// The actions the printer left out of its last complete list (<see cref="PrinterStatus.MissingActions"/>) for which
    /// something is still saved.
    /// </summary>
    public IReadOnlyList<string> MissingActionIds() =>
        Status is { HasMissingActions: true } status
            ? ChangedActionIds().Intersect(status.MissingActions.Select(a => a.ActionId), StringComparer.Ordinal).ToList()
            : [];

    /// <summary>
    /// Forgets now what users changed about these actions, instead of after <see cref="DaysBeforeMissingActionIsForgotten"/>
    /// days. The caller has checked that the printer no longer offers them. Nothing to forget changes nothing.
    /// </summary>
    /// <param name="actionIds">The ids under which the printer offered the actions.</param>
    public void ForgetMissingActions(IReadOnlySet<string> actionIds)
    {
        ArgumentNullException.ThrowIfNull(actionIds);
        if (!ChangedActionIds().Any(actionIds.Contains))
        {
            return;
        }

        ForgetActions(actionIds);
        if (Status is { HasMissingActions: true } status)
        {
            status.SetMissingActions(status.MissingActions.Where(a => !actionIds.Contains(a.ActionId)).ToList());
        }
    }

    private void ForgetActions(IReadOnlySet<string> forgotten)
    {
        // New lists, so that EF sees the columns change.
        _actionCustomizations = _actionCustomizations.Where(c => !forgotten.Contains(c.ActionId)).ToList();
        _hiddenActionIds = _hiddenActionIds.Where(h => !forgotten.Contains(h)).ToList();
        _pinnedActionIds = _pinnedActionIds.Where(p => !forgotten.Contains(p)).ToList();
        _unpinnedActionIds = _unpinnedActionIds.Where(p => !forgotten.Contains(p)).ToList();
        _actionOrder = _actionOrder.Where(o => !forgotten.Contains(o)).ToList();
        RaiseChanged();
    }

    private IEnumerable<string> ChangedActionIds() =>
        _actionCustomizations.Select(c => c.ActionId)
            .Concat(_hiddenActionIds)
            .Concat(_pinnedActionIds)
            .Concat(_unpinnedActionIds)
            .Concat(_actionOrder)
            .Distinct(StringComparer.Ordinal);

    /// <summary>Stores the encrypted secrets, or none.</summary>
    public void StoreSecrets(string? protectedSecrets)
    {
        var stored = string.IsNullOrEmpty(protectedSecrets) ? null : protectedSecrets;
        if (string.Equals(ProtectedSecrets, stored, StringComparison.Ordinal))
        {
            return;
        }

        ProtectedSecrets = stored;

        // A new printer reports its secrets with PrinterAdded.
        if (!DomainEvents.OfType<PrinterAdded>().Any())
        {
            RaiseChanged();
        }
    }

    private bool SameSettings(IReadOnlyDictionary<string, string> settings) =>
        Settings.Count == settings.Count
        && settings.All(kv => Settings.TryGetValue(kv.Key, out var value) && string.Equals(value, kv.Value, StringComparison.Ordinal));

    private void EnsureSameWorkspace(Agent agent)
    {
        if (agent.WorkspaceId != WorkspaceId)
        {
            throw new ValidationException(nameof(AgentId), "The agent is in another workspace.");
        }
    }

    private void ChangeAgent(Guid? agentId)
    {
        if (AgentId == agentId)
        {
            return;
        }

        var previous = AgentId;
        AgentId = agentId;
        Raise(new PrinterAgentChanged(Id, WorkspaceId, agentId, previous));
    }

    // One PrinterChanged per save is enough: it names the printer, not what changed.
    private void RaiseChanged()
    {
        if (!DomainEvents.OfType<PrinterChanged>().Any())
        {
            Raise(new PrinterChanged(Id, WorkspaceId));
        }
    }
}
