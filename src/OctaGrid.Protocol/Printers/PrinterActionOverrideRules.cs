using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Printers;

/// <summary>
/// What users may change about a printer's actions, and how the changes apply. The backend checks a change before it
/// saves it and the agent checks it again before it applies it, so an action never shows or runs with a change that
/// breaks these rules. One exception: the agent applies a change with an empty list of states, and the action then runs
/// in none (<see cref="PrinterActionOverride.AvailableStates"/>).
/// </summary>
public static class PrinterActionOverrideRules
{
    /// <summary>The most actions of one printer users may change.</summary>
    public const int MaxOverrides = 200;

    /// <summary>The most action ids an order may list.</summary>
    public const int MaxOrder = 1000;

    /// <summary>The problems with a change, by field; empty when it may be saved and applied.</summary>
    /// <param name="change">The change to check.</param>
    /// <returns>The error messages by field name.</returns>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Validate(PrinterActionOverride change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var errors = new Dictionary<string, IReadOnlyList<string>>();
        if (!IsActionId(change.ActionId))
        {
            errors[nameof(change.ActionId)] = [$"An action id has 1 to {PrinterActionRules.MaxIdLength} characters."];
        }

        if (change.Name is { } name
            && (string.IsNullOrWhiteSpace(name) || name.Trim().Length > UserPrinterActionRules.MaxNameLength || UserPrinterActionRules.HasControl(name)))
        {
            errors[nameof(change.Name)] = [$"Give the action a name of at most {UserPrinterActionRules.MaxNameLength} characters on one line."];
        }

        if (change.Description is { } description
            && (description.Length > UserPrinterActionRules.MaxDescriptionLength || UserPrinterActionRules.HasControl(description)))
        {
            errors[nameof(change.Description)] = [$"The description can have at most {UserPrinterActionRules.MaxDescriptionLength} characters on one line."];
        }

        if (change.Icon is { } icon && !PrinterActionRules.IsIconName(icon))
        {
            errors[nameof(change.Icon)] = [$"An icon name has at most {PrinterActionRules.MaxIconLength} characters: a-z, 0-9 and '-'."];
        }

        if (change.Color is { } color && !PrinterActionRules.IsColor(color))
        {
            errors[nameof(change.Color)] = ["A colour is six hex digits, such as 3FB68B."];
        }

        if (change.Revision is { } revision && !IsActionId(revision))
        {
            errors[nameof(change.Revision)] = [$"A revision has 1 to {PrinterActionRules.MaxIdLength} characters."];
        }

        if (change.Danger is { } danger && !Enum.IsDefined(danger))
        {
            errors[nameof(change.Danger)] = ["Choose a danger level."];
        }

        if (change.AvailableStates is { } states && (states.Count == 0 || states.Any(s => !Enum.IsDefined(s))))
        {
            errors[nameof(change.AvailableStates)] = ["Choose at least one printer state in which the action may run."];
        }

        return errors;
    }

    /// <summary>Whether the change keeps everything the connector says, so there is nothing to save.</summary>
    /// <param name="change">The change.</param>
    public static bool IsEmpty(PrinterActionOverride change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return change is { Name: null, Description: null, Icon: null, Color: null, Danger: null, AvailableStates: null };
    }

    /// <summary>
    /// Whether the change was made for another <see cref="PrinterActionDescriptor.Revision"/> of the action than the one
    /// the printer offers now, so its danger and states no longer apply. A change without a revision is outdated once the
    /// action has one, since nothing shows it was made for that code; an action without a revision outdates nothing.
    /// </summary>
    /// <param name="action">The action as the printer offers it.</param>
    /// <param name="change">The change saved for it.</param>
    public static bool IsOutdated(PrinterActionDescriptor action, PrinterActionOverride change)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(change);
        return action.Revision is { } now && !string.Equals(now, change.Revision, StringComparison.Ordinal);
    }

    /// <summary>Whether <paramref name="actionId"/> has the form of an action id: 1 to <see cref="PrinterActionRules.MaxIdLength"/> characters, not only spaces.</summary>
    /// <param name="actionId">The id.</param>
    public static bool IsActionId(string? actionId) =>
        !string.IsNullOrWhiteSpace(actionId) && actionId.Length <= PrinterActionRules.MaxIdLength;

    /// <summary>The problems with an order of actions; empty when it may be saved.</summary>
    /// <param name="order">The action ids, first to last.</param>
    /// <returns>The error messages.</returns>
    public static IReadOnlyList<string> ValidateOrder(IReadOnlyList<string> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.Count > MaxOrder)
        {
            return [$"An order can list at most {MaxOrder} actions."];
        }

        if (!order.All(IsActionId))
        {
            return [$"An action id has 1 to {PrinterActionRules.MaxIdLength} characters."];
        }

        return order.Distinct(StringComparer.Ordinal).Count() == order.Count ? [] : ["An order lists each action once."];
    }

    /// <summary>The action as changed: every value the change sets replaces the connector's.</summary>
    /// <param name="action">The action as the printer offers it.</param>
    /// <param name="change">The change, which <see cref="Validate"/> accepted or refused only for an empty list of states; null or another action's leaves it as it is.</param>
    /// <returns>The changed action.</returns>
    public static PrinterActionDescriptor Apply(PrinterActionDescriptor action, PrinterActionOverride? change)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (change is null || !string.Equals(change.ActionId, action.Id, StringComparison.Ordinal))
        {
            return action;
        }

        var outdated = IsOutdated(action, change);
        return action with
        {
            Name = change.Name?.Trim() ?? action.Name,
            Description = change.Description is { } description
                ? string.IsNullOrWhiteSpace(description) ? null : description.Trim()
                : action.Description,
            Icon = change.Icon ?? action.Icon,
            Color = change.Color ?? action.Color,
            Danger = outdated ? action.Danger : change.Danger ?? action.Danger,
            AvailableStates = outdated ? action.AvailableStates : change.AvailableStates ?? action.AvailableStates,
        };
    }

    /// <summary>
    /// The actions as users set them: each changed by its entry of <paramref name="overrides"/>, then put in
    /// <paramref name="order"/>; the actions it does not list follow in their own order.
    /// </summary>
    /// <param name="actions">The actions as the printer offers them.</param>
    /// <param name="overrides">The changes, which <see cref="Validate"/> accepted or refused only for an empty list of states.</param>
    /// <param name="order">The action ids in the order users put them.</param>
    /// <returns>The actions to list.</returns>
    public static IReadOnlyList<PrinterActionDescriptor> Arrange(
        IReadOnlyList<PrinterActionDescriptor> actions,
        IReadOnlyList<PrinterActionOverride> overrides,
        IReadOnlyList<string> order)
    {
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(overrides);
        ArgumentNullException.ThrowIfNull(order);
        var changes = overrides
            .GroupBy(o => o.ActionId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var positions = order
            .Select((id, index) => (id, index))
            .GroupBy(p => p.id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().index, StringComparer.Ordinal);
        return actions
            .Select((action, index) => (action: Apply(action, changes.GetValueOrDefault(action.Id)), index))
            .OrderBy(a => positions.TryGetValue(a.action.Id, out var position) ? position : order.Count + a.index)
            .Select(a => a.action)
            .ToList();
    }
}
