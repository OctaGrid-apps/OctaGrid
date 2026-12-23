using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Services;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.Events;

/// <summary>
/// Agents whose printers could not be sent after a saved change, sent their complete set again while the backend runs.
/// Without this, a connected agent would keep old settings, or keep watching a printer the user disabled, until the
/// next change or reconnect.
/// </summary>
public sealed class AgentProfileRetries : BackgroundRetries<Guid>
{
    private readonly ILogger<AgentProfileRetries> _logger;

    public AgentProfileRetries(IServiceScopeFactory scopes, TimeProvider? time = null, ILogger<AgentProfileRetries>? logger = null)
        : base(scopes, time)
    {
        _logger = logger ?? NullLogger<AgentProfileRetries>.Instance;
    }

    protected override async Task RetryAsync(IServiceProvider services, Guid agentId, CancellationToken cancellationToken)
    {
        try
        {
            await services.GetRequiredService<AgentProfilesService>().PushIfChanged(agentId, cancellationToken);
        }
        catch (AgentUnavailableException)
        {
            // Done all the same: the agent gets the complete set when it connects again.
            _logger.LogInformation("Agent {AgentId} is no longer connected; it gets its printers when it connects", agentId);
        }
    }

    protected override void StillFailing(Exception exception, Guid agentId) =>
        _logger.LogWarning(exception, "Could not send agent {AgentId} its printers yet; trying again later", agentId);
}
