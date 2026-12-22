using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Authorization;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Services;

/// <summary>
/// How a printer's actions are set up: the actions users write for it, G-code its agent offers next to the connector's
/// actions; what users changed about the connector's actions; their order; and which of them are hidden or pinned. Reading and
/// changing its own actions needs <see cref="Permission.SendCommands"/>, because they are G-code; who may run one is
/// decided by its danger, like any other action. Changing a connector's action needs it too, because a change can let
/// more users run it or let it run in more printer states. Ordering, hiding and pinning actions changes only what everyone
/// sees, so it needs <see cref="Permission.ManagePrinters"/>. A saved change reaches the agent through the outbox, with the
/// printer's profile.
/// </summary>
public sealed class PrinterActionSettingsService
{
    private readonly WorkspaceAccess _access;
    private readonly OctaGridContext _context;
    private readonly ILogger<PrinterActionSettingsService> _logger;

    public PrinterActionSettingsService(OctaGridContext context, WorkspaceAccess access, ILogger<PrinterActionSettingsService>? logger = null)
    {
        _context = context;
        _access = access;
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

    /// <summary>The ids of the printer's actions that are hidden from everyone.</summary>
    /// <exception cref="NotFoundException">There is no such printer.</exception>
    /// <exception cref="ForbiddenException">The user may not see the printer.</exception>
    public async Task<IReadOnlyList<string>> Hidden(Guid userId, Guid printerId, CancellationToken cancellationToken)
    {
        var printer = await Load(userId, printerId, track: false, cancellationToken, Permission.View);
        return printer.HiddenActionIds.ToList();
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

    /// <summary>Which of the printer's actions users pinned, in their order, and which pinned by default they unpinned.</summary>
    /// <exception cref="NotFoundException">There is no such printer.</exception>
    /// <exception cref="ForbiddenException">The user may not see the printer.</exception>
    public async Task<PrinterActionPins> Pinned(Guid userId, Guid printerId, CancellationToken cancellationToken)
    {
        var printer = await Load(userId, printerId, track: false, cancellationToken, Permission.View);
        return new PrinterActionPins { Pinned = printer.PinnedActionIds.ToList(), Unpinned = printer.UnpinnedActionIds.ToList() };
    }

    /// <summary>Saves what is pinned and unpinned for everyone, in place of what was saved before.</summary>
    /// <exception cref="ValidationException">The pins have an id that is not an action id, one twice, or too many.</exception>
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

        printer.PinActions(pins.Pinned, pins.Unpinned);
        await _context.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Pinned {Count} actions of printer {PrinterId} by user {UserId}", pins.Pinned.Count, printerId, userId);
    }

    /// <summary>What users changed about the printer's actions, one entry per changed action.</summary>
    /// <exception cref="NotFoundException">There is no such printer.</exception>
    /// <exception cref="ForbiddenException">The user may not see the printer.</exception>
    public async Task<IReadOnlyList<PrinterActionOverride>> Overrides(Guid userId, Guid printerId, CancellationToken cancellationToken)
    {
        var printer = await Load(userId, printerId, track: false, cancellationToken, Permission.View);
        return printer.ActionCustomizations.Select(ToDto).ToList();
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
