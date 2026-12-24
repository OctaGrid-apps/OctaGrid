using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Protocol.AgentLink;

namespace OctaGrid.Application.Agents;

/// <summary>
/// Hands each agent notification to every subscription of its channel. Links use it to implement
/// <see cref="IAgentLink.Subscribe"/>. It is thread-safe and never blocks the thread that reports.
/// </summary>
public sealed class AgentNotificationFanOut
{
    private readonly Lock _lock = new();
    private readonly ILogger<AgentNotificationFanOut> _logger;
    private AgentNotificationSubscription[] _subscriptions = [];

    public AgentNotificationFanOut(ILogger<AgentNotificationFanOut>? logger = null)
    {
        _logger = logger ?? NullLogger<AgentNotificationFanOut>.Instance;
    }

    /// <summary>Adds a listener on <paramref name="channel"/>.</summary>
    public AgentNotificationSubscription Subscribe(AgentNotificationChannel channel)
    {
        var subscription = new AgentNotificationSubscription(channel, Remove);
        lock (_lock)
        {
            _subscriptions = [.. _subscriptions, subscription];
        }

        return subscription;
    }

    /// <summary>
    /// Queues a notification for every listener on its channel. One that this version does not know, from a newer agent,
    /// is skipped.
    /// </summary>
    public void Publish(AgentNotificationEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        if (envelope.Notification is UnknownAgentNotification unknown)
        {
            // Debug, because a newer agent may send it as often as telemetry.
            _logger.LogDebug("Skipped the unknown notification {WireName} of agent {AgentId}", unknown.WireName, envelope.AgentId);
            return;
        }

        var channel = envelope.Notification.Channel;
        // Read without the lock: the array is replaced as a whole and never changed.
        foreach (var subscription in Volatile.Read(ref _subscriptions))
        {
            if (subscription.Channel == channel)
            {
                subscription.TryWrite(envelope);
            }
        }
    }

    private void Remove(AgentNotificationSubscription subscription)
    {
        lock (_lock)
        {
            _subscriptions = _subscriptions.Where(s => s != subscription).ToArray();
        }
    }
}
