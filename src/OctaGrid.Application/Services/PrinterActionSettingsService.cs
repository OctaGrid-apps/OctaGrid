using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Authorization;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Services;

/// <summary>
/// How a printer's actions are set up: the actions users write for it, G-code its agent offers next to the connector's
/// actions; what users changed about the connector's actions; their order; and which of them are hidden or pinned. Reading and
/// changing its own actions needs <see cref="Permission.SendCommands"/>, because they are G-code; who may run one is
/// decided by its danger, like any other action. Changing a connector's action needs it too, because a change can let
/// more users run it or let it run in more printer states. Ordering, hiding and pinning actions changes only what everyone
/// sees, so it needs <see cref="Permission.ManagePrinters"/>. Clearing what is saved about actions the printer no longer
/// offers does both, so it needs both. A saved change reaches the agent through the outbox, with the
/// printer's profile.
/// </summary>
public sealed class PrinterActionSettingsService
{
    private readonly WorkspaceAccess _access;
    private readonly OctaGridContext _context;
    private readonly IAgentLink _link;
    private readonly ILogger<PrinterActionSettingsService> _logger;
    private readonly AgentProfilesService _profiles;
    private readonly PrinterRouting _routing;
    private readonly TimeProvider _time;

    public PrinterActionSettingsService(OctaGridContext context, WorkspaceAccess access, PrinterRouting routing, IAgentLink link, AgentProfilesService profiles,
        TimeProvider? time = null, ILogger<PrinterActionSettingsService>? logger = null)
    {
        _context = context;
        _access = access;
        _routing = routing;
        _link = link;
        _profiles = profiles;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<PrinterActionSettingsService>.Instance;
    }

    /// <summary>The printer's own actions, in their order, with their G-code.</summary>
    /// <exception cref="NotFoundException">There is no such printer.</exception>
    /// <exception cref="ForbiddenException">The user may not send commands to the printer.</exception>
    public async Task<IReadOnlyList<UserPrinterAction>> List(Guid userId, Guid printerId, CancellationToken cancellationToken)
    {
        var printer = await Load(userId, printerId, track: false, cancellationToken);
        return printer.UserActions.OrderBy(a => a.Position).Select(ToDto).ToList();
    }

    /// <summary>
    /// Adds the action (its id is <see cref="Guid.Empty"/>) or replaces the printer's action with that id, after
    /// <see cref="UserPrinterActionRules"/> accepted it.
    /// </summary>
    /// <returns>The saved action, with its id.</returns>
    /// <exception cref="ValidationException">The action breaks a rule, or the printer has as many actions as it may.</exception>
    /// <exception cref="NotFoundException">There is no such printer, or it has no action with that id.</exception>
    /// <exception cref="ForbiddenException">The user may not send commands to the printer.</exception>
    public async Task<UserPrinterAction> Save(Guid userId, Guid printerId, UserPrinterAction action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        var printer = await Load(userId, printerId, track: true, cancellationToken);

        var failures = UserPrinterActionRules.Validate(action);
        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        var saved = SaveTo(printer, action);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Saved action {ActionId} of printer {PrinterId} by user {UserId}", saved.Id, printerId, userId);
        return ToDto(saved);
    }

    /// <summary>Removes one of the printer's own actions.</summary>
    /// <exception cref="NotFoundException">There is no such printer, or it has no action with that id.</exception>
    /// <exception cref="ForbiddenException">The user may not send commands to the printer.</exception>
    public async Task Delete(Guid userId, Guid printerId, Guid actionId, CancellationToken cancellationToken)
    {
        var printer = await Load(userId, printerId, track: true, cancellationToken);
        printer.RemoveUserAction(actionId, UserPrinterActionRules.ActionIdOf(actionId));
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Deleted action {ActionId} of printer {PrinterId} by user {UserId}", actionId, printerId, userId);
    }

    /// <summary>The actions the printer offers now, with the state of its toggles and what is saved about how they are shown.</summary>
    /// <exception cref="ValidationException">The printer has no agent.</exception>
    /// <exception cref="AgentUnavailableException">The agent cannot be reached or did not answer in time.</exception>
    /// <exception cref="NotFoundException">There is no such printer, or it is not connected.</exception>
    /// <exception cref="ForbiddenException">The user may not see the printer.</exception>
    public async Task<OfferedPrinterActions> Offered(Guid userId, Guid printerId, CancellationToken cancellationToken)
    {
        var agentId = await _routing.AgentOf(userId, printerId, Permission.View, cancellationToken);
        var offered = await _link.SendAsync(agentId, new GetPrinterActionsRequest(printerId), cancellationToken);

        // Read last, because the agent can take long: what users save meanwhile is in the answer.
        return new OfferedPrinterActions(offered.Actions, await Preferences(userId, printerId, cancellationToken));
    }

    /// <summary>What is saved about how the printer's actions are shown: pinned, hidden and changed ones. Does not ask its agent.</summary>
    /// <exception cref="NotFoundException">There is no such printer.</exception>
    /// <exception cref="ForbiddenException">The user may not see the printer.</exception>
    public async Task<PrinterActionPreferences> Preferences(Guid userId, Guid printerId, CancellationToken cancellationToken)
    {
        var printer = await Load(userId, printerId, track: false, cancellationToken, Permission.View);
        return new PrinterActionPreferences(
            new PrinterActionPins { PrinterVersion = printer.Version, Pinned = printer.PinnedActionIds.ToList(), Unpinned = printer.UnpinnedActionIds.ToList() },
            printer.HiddenActionIds.ToList(),
            printer.ActionCustomizations.Select(ToDto).ToList());
    }

    /// <summary>Hides one of the printer's actions from everyone, or shows it again.</summary>
    /// <exception cref="ValidationException">The id is not an action id, or the printer hides as many actions as it may.</exception>
    /// <exception cref="NotFoundException">There is no such printer.</exception>
    /// <exception cref="ForbiddenException">The user may not manage the printer.</exception>
    public async Task SetHidden(Guid userId, Guid printerId, string actionId, bool hidden, CancellationToken cancellationToken)
    {
        var printer = await Load(userId, printerId, track: true, cancellationToken, Permission.ManagePrinters);
        printer.SetActionHidden(actionId, hidden);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Action {ActionId} of printer {PrinterId} hidden: {Hidden}, by user {UserId}", actionId, printerId, hidden, userId);
    }

    /// <summary>Saves what is pinned and unpinned for everyone, in place of what was saved before.</summary>
    /// <exception cref="ValidationException">The pins have an id that is not an action id, one twice, or too many.</exception>
    /// <exception cref="ConflictException">The printer changed since the pins were read.</exception>
    /// <exception cref="NotFoundException">There is no such printer.</exception>
    /// <exception cref="ForbiddenException">The user may not manage the printer.</exception>
    public async Task SetPinned(Guid userId, Guid printerId, PrinterActionPins pins, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pins);
        var printer = await Load(userId, printerId, track: true, cancellationToken, Permission.ManagePrinters);

        var failures = pins.Validate();
        if (failures.Count > 0)
        {
            throw new ValidationException("pins", failures[0]);
        }

        if (printer.Version != pins.PrinterVersion)
        {
            throw new ConflictException();
        }

        printer.PinActions(pins.Pinned, pins.Unpinned);
        await _context.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Pinned {Count} actions of printer {PrinterId} by user {UserId}", pins.Pinned.Count, printerId, userId);
    }

    /// <summary>
    /// Saves what the user changed about one of the printer's actions, after <see cref="PrinterActionOverrideRules"/>
    /// accepted it, in place of an earlier change of it. A change that keeps everything resets the action.
    /// </summary>
    /// <exception cref="ValidationException">The change breaks a rule, or the printer has as many changed actions as it may.</exception>
    /// <exception cref="NotFoundException">There is no such printer.</exception>
    /// <exception cref="ForbiddenException">The user may not send commands to the printer.</exception>
    public async Task SaveOverride(Guid userId, Guid printerId, PrinterActionOverride change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var printer = await Load(userId, printerId, track: true, cancellationToken);

        var failures = PrinterActionOverrideRules.Validate(change);
        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        if (PrinterActionOverrideRules.IsEmpty(change))
        {
            printer.ResetAction(change.ActionId);
        }
        else
        {
            printer.CustomizeAction(new PrinterActionCustomization(
                change.ActionId,
                change.Name?.Trim(),
                change.Description is { } description ? description.Trim() : null,
                change.Icon,
                change.Color,
                change.Danger,
                change.AvailableStates?.Distinct().ToList(),
                change.Revision));
        }

        await _context.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Changed action {ActionId} of printer {PrinterId} by user {UserId}", change.ActionId, printerId, userId);
    }

    /// <summary>Forgets what users changed about one of the printer's actions, so it is as its connector says.</summary>
    /// <exception cref="NotFoundException">There is no such printer.</exception>
    /// <exception cref="ForbiddenException">The user may not send commands to the printer.</exception>
    public async Task ResetOverride(Guid userId, Guid printerId, string actionId, CancellationToken cancellationToken)
    {
        var printer = await Load(userId, printerId, track: true, cancellationToken);
        printer.ResetAction(actionId);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Reset action {ActionId} of printer {PrinterId} by user {UserId}", actionId, printerId, userId);
    }

    /// <summary>Puts the printer's actions in the given order, for everyone.</summary>
    /// <exception cref="ValidationException">The order lists an id that is not an action id, twice, or too many.</exception>
    /// <exception cref="NotFoundException">There is no such printer.</exception>
    /// <exception cref="ForbiddenException">The user may not manage the printer.</exception>
    public async Task SetOrder(Guid userId, Guid printerId, IReadOnlyList<string> actionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actionIds);
        var printer = await Load(userId, printerId, track: true, cancellationToken, Permission.ManagePrinters);

        var failures = PrinterActionOverrideRules.ValidateOrder(actionIds);
        if (failures.Count > 0)
        {
            throw new ValidationException("actionIds", failures[0]);
        }

        printer.OrderActions(actionIds);
        await _context.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Ordered the actions of printer {PrinterId} by user {UserId}", printerId, userId);
    }

    /// <summary>
    /// The actions the printer no longer offers for which something is still saved. The printer left them out of a complete
    /// list while it was online; one that is off or still reading its macros adds none.
    /// </summary>
    /// <exception cref="NotFoundException">There is no such printer.</exception>
    /// <exception cref="ForbiddenException">The user may not both manage the printer and send commands to it.</exception>
    public async Task<MissingPrinterActions> Missing(Guid userId, Guid printerId, CancellationToken cancellationToken)
    {
        var printer = await LoadToClear(userId, printerId, track: false, cancellationToken);
        return new MissingPrinterActions(printer.Version, printer.MissingActionIds().Select(id => ToMissing(printer, id)).ToList());
    }

    /// <summary>
    /// Forgets everything saved about these actions, after the printer's agent confirmed that it no longer offers any of
    /// them. Clears all of them or none.
    /// </summary>
    /// <param name="userId">Who clears them.</param>
    /// <param name="printerId">The printer.</param>
    /// <param name="actionIds">The actions the user agreed to clear.</param>
    /// <param name="printerVersion">The <see cref="MissingPrinterActions.PrinterVersion"/> the user reviewed.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <exception cref="ValidationException">The printer has no agent, or cannot list all its actions now.</exception>
    /// <exception cref="ConflictException">One of the actions is not missing any more, or the printer was changed since the user reviewed them.</exception>
    /// <exception cref="AgentUnavailableException">The agent cannot be reached or did not answer in time.</exception>
    /// <exception cref="NotFoundException">There is no such printer, or it is not connected.</exception>
    /// <exception cref="ForbiddenException">The user may not both manage the printer and send commands to it.</exception>
    public async Task ClearMissing(Guid userId, Guid printerId, IReadOnlyList<string> actionIds, long printerVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actionIds);
        var candidate = await LoadToClear(userId, printerId, track: false, cancellationToken);
        var agentId = candidate.AgentId
            ?? throw new ValidationException(nameof(Printer.AgentId), "The printer has no agent to connect to it.");

        if (candidate.Version != printerVersion)
        {
            throw new ConflictException();
        }

        var listed = await ReadInventory(agentId, printerId, cancellationToken);
        if (listed is null)
        {
            throw new ValidationException("actionIds", "The printer cannot list all its actions now. Try again when it is connected and ready.");
        }

        var printer = await LoadToClear(userId, printerId, track: true, cancellationToken);
        var confirmed = actionIds.ToHashSet(StringComparer.Ordinal);

        // The list is older than this read: an action that came back since changes only the status, not the version.
        if (printer.AgentId != agentId || printer.Version != candidate.Version
            || !(printer.Status?.MissingActions ?? []).SequenceEqual(candidate.Status?.MissingActions ?? [])
            || confirmed.Overlaps(CompleteActionInventory.WithUserActions(listed, printer))
            || !confirmed.IsSubsetOf(printer.MissingActionIds()))
        {
            throw new ConflictException();
        }

        printer.ForgetMissingActions(confirmed);
        await _context.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Cleared what was saved about {Count} missing actions of printer {PrinterId} by user {UserId}", confirmed.Count, printerId, userId);
    }

    // The agent may still run the printer as it was before the last saved change, with another connector's actions.
    private async Task<HashSet<string>?> ReadInventory(Guid agentId, Guid printerId, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            await _profiles.PushIfChanged(agentId, timeout.Token).WaitAsync(CompleteActionInventory.ReadTimeout, _time, cancellationToken);
            return await CompleteActionInventory.ReadAsync(_link, _time, agentId, printerId, cancellationToken);
        }
        catch (TimeoutException)
        {
            timeout.Cancel();
            throw new AgentUnavailableException(agentId, "The agent did not list the printer's actions in time. Try again.");
        }
    }

    private async Task<Printer> LoadToClear(Guid userId, Guid printerId, bool track, CancellationToken cancellationToken)
    {
        var printer = await Load(userId, printerId, track, cancellationToken, Permission.ManagePrinters);
        await _access.Require(userId, printer.WorkspaceId, Permission.SendCommands, cancellationToken);
        return printer;
    }

    private static MissingPrinterAction ToMissing(Printer printer, string id)
    {
        var customization = printer.ActionCustomizations.FirstOrDefault(c => string.Equals(c.ActionId, id, StringComparison.Ordinal));
        return new MissingPrinterAction(id)
        {
            Name = customization?.Name,
            IsCustomized = customization is not null,
            IsHidden = printer.HiddenActionIds.Contains(id, StringComparer.Ordinal),
            IsPinned = printer.PinnedActionIds.Contains(id, StringComparer.Ordinal),
            IsUnpinned = printer.UnpinnedActionIds.Contains(id, StringComparer.Ordinal),
            IsOrdered = printer.ActionOrder.Contains(id, StringComparer.Ordinal),
        };
    }

    private async Task<Printer> Load(Guid userId, Guid printerId, bool track, CancellationToken cancellationToken, Permission permission = Permission.SendCommands)
    {
        var query = track ? _context.Printers : _context.Printers.AsNoTracking();
        var printer = await query.FirstOrDefaultAsync(p => p.Id == printerId, cancellationToken)
            ?? throw new NotFoundException(nameof(Printer), printerId);
        await _access.Require(userId, printer.WorkspaceId, permission, cancellationToken);
        return printer;
    }

    /// <summary>
    /// Adds the action to the printer, or replaces the one with its id. <see cref="UserPrinterActionRules"/> must have
    /// accepted it.
    /// </summary>
    internal static PrinterUserAction SaveTo(Printer printer, UserPrinterAction action) =>
        printer.SaveUserAction(
            action.Id,
            action.Name.Trim(),
            string.IsNullOrWhiteSpace(action.Description) ? null : action.Description.Trim(),
            string.IsNullOrWhiteSpace(action.Icon) ? null : action.Icon.Trim(),
            action.Color,
            action.Gcode,
            action.Danger,
            action.AvailableStates.Distinct().ToList(),
            action.Parameters ?? [],
            (action.ChoiceValues ?? []).Select(c => new PrinterUserActionChoice(c.ParameterKey, c.Name, new Dictionary<string, double>(c.Values, StringComparer.Ordinal))).ToList());

    internal static UserPrinterAction ToDto(PrinterUserAction action) =>
        new(action.Id, action.Name, action.Gcode, action.Danger, action.AvailableStates)
        {
            Description = action.Description,
            Icon = action.Icon,
            Color = action.Color,
            Parameters = action.Parameters,
            ChoiceValues = action.ChoiceValues.Select(c => new UserPrinterActionChoice(c.ParameterKey, c.Name, c.Values)).ToList(),
        };

    internal static PrinterActionOverride ToDto(PrinterActionCustomization customization) =>
        new(customization.ActionId)
        {
            Name = customization.Name,
            Description = customization.Description,
            Icon = customization.Icon,
            Color = customization.Color,
            Danger = customization.Danger,
            AvailableStates = customization.AvailableStates,
            Revision = customization.Revision,
        };
}
