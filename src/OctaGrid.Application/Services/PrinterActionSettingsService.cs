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
/// actions, and which of its actions are hidden. Reading and changing its own actions needs
/// <see cref="Permission.SendCommands"/>, because they are G-code; who may run one is decided by its danger, like any
/// other action. Hiding an action changes what everyone sees, so it needs <see cref="Permission.ManagePrinters"/>. A
/// saved change reaches the agent through the outbox, with the printer's profile.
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

        var saved = printer.SaveUserAction(
            action.Id,
            action.Name.Trim(),
            string.IsNullOrWhiteSpace(action.Description) ? null : action.Description.Trim(),
            string.IsNullOrWhiteSpace(action.Icon) ? null : action.Icon.Trim(),
            action.Gcode,
            action.Danger,
            action.AvailableStates.Distinct().ToList(),
            action.Parameters,
            action.ChoiceValues.Select(c => new PrinterUserActionChoice(c.ParameterKey, c.Name, new Dictionary<string, double>(c.Values, StringComparer.Ordinal))).ToList());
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

    private async Task<Printer> Load(Guid userId, Guid printerId, bool track, CancellationToken cancellationToken, Permission permission = Permission.SendCommands)
    {
        var query = track ? _context.Printers : _context.Printers.AsNoTracking();
        var printer = await query.FirstOrDefaultAsync(p => p.Id == printerId, cancellationToken)
            ?? throw new NotFoundException(nameof(Printer), printerId);
        await _access.Require(userId, printer.WorkspaceId, permission, cancellationToken);
        return printer;
    }

    internal static UserPrinterAction ToDto(PrinterUserAction action) =>
        new(action.Id, action.Name, action.Gcode, action.Danger, action.AvailableStates)
        {
            Description = action.Description,
            Icon = action.Icon,
            Parameters = action.Parameters,
            ChoiceValues = action.ChoiceValues.Select(c => new UserPrinterActionChoice(c.ParameterKey, c.Name, c.Values)).ToList(),
        };
}
