using Microsoft.EntityFrameworkCore;
using OctaGrid.Data;
using OctaGrid.Data.Events;

namespace OctaGrid.Application.Events;

/// <summary>
/// Has an agent sent its printers again whenever a saved change affects one of them, so its set always equals the
/// saved printers assigned to it. Sending them when an agent connects is the link host's part. The send itself is left
/// to <see cref="AgentProfilePushes"/>: waiting for an agent here would hold up every event saved after this one.
/// </summary>
public sealed class AgentProfilesPublisher : IDomainEventHandler
{
    private readonly OctaGridContext _context;
    private readonly AgentProfilePushes _pushes;

    public AgentProfilesPublisher(OctaGridContext context, AgentProfilePushes pushes)
    {
        _context = context;
        _pushes = pushes;
    }

    /// <inheritdoc />
    public async Task HandleAsync(DomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        Guid?[] agents = domainEvent switch
        {
            PrinterAdded e => [e.AgentId],
            PrinterRemoved e => [e.AgentId],
            PrinterAgentChanged e => [e.AgentId, e.PreviousAgentId],
            PrinterChanged e => [await AgentOf(e.PrinterId, cancellationToken)],
            _ => [],
        };

        foreach (var agentId in agents.OfType<Guid>().Distinct())
        {
            _pushes.Request(agentId);
        }
    }

    // The printer may be gone by the time the event is delivered; then its removal pushes the set.
    private Task<Guid?> AgentOf(Guid printerId, CancellationToken cancellationToken) =>
        _context.Printers
            .AsNoTracking()
            .Where(p => p.Id == printerId)
            .Select(p => p.AgentId)
            .FirstOrDefaultAsync(cancellationToken);
}
