using Microsoft.EntityFrameworkCore;
using OctaGrid.Application.Secrets;
using OctaGrid.Application.Services;
using OctaGrid.Protocol.Printers;
using OctaGrid.Data;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Application.Agents;

/// <summary>
/// The enabled printers of an agent, with their settings and decrypted secrets, as pushed to the agent.
/// Backend-only: checks no user, and its result must never reach a client.
/// </summary>
public sealed class PrinterProfiles
{
    private readonly OctaGridContext _context;
    private readonly PrinterSecretStore _secrets;

    public PrinterProfiles(OctaGridContext context, PrinterSecretStore secrets)
    {
        _context = context;
        _secrets = secrets;
    }

    public async Task<IReadOnlyList<PrinterProfile>> ForAgent(Guid agentId, CancellationToken cancellationToken)
    {
        var printers = await _context.Printers
            .AsNoTracking()
            .Where(p => p.AgentId == agentId && p.Enabled)
            .Select(p => new { p.Id, p.ConnectorId, p.Settings, p.ProtectedSecrets })
            .ToListAsync(cancellationToken);

        // The connector receives plain settings and secrets together, by the keys it declared.
        return printers
            .Select(p =>
            {
                var settings = new Dictionary<string, string>(p.Settings);
                foreach (var (key, value) in _secrets.Read(p.Id, p.ProtectedSecrets).Values)
                {
                    settings[key] = value;
                }

                return new PrinterProfile(p.Id, p.ConnectorId, settings);
            })
            .ToList();
    }

    /// <summary>The actions users wrote for the agent's enabled printers, by printer; printers without any are left out.</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<UserPrinterAction>>> UserActionsForAgent(Guid agentId, CancellationToken cancellationToken)
    {
        var printers = await _context.Printers
            .AsNoTracking()
            .Where(p => p.AgentId == agentId && p.Enabled && p.UserActions.Any())
            .ToListAsync(cancellationToken);
        return printers.ToDictionary(
            p => p.Id,
            p => (IReadOnlyList<UserPrinterAction>)p.UserActions.OrderBy(a => a.Position).Select(PrinterActionSettingsService.ToDto).ToList());
    }

    /// <summary>The agent's disabled printers: not run by the agent, but their data is kept.</summary>
    public async Task<IReadOnlyList<Guid>> DisabledForAgent(Guid agentId, CancellationToken cancellationToken) =>
        await _context.Printers
            .AsNoTracking()
            .Where(p => p.AgentId == agentId && !p.Enabled)
            .Select(p => p.Id)
            .ToListAsync(cancellationToken);
}
