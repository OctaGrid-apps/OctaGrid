using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Services;
using OctaGrid.Application.Telemetry;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Notifications;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Application.Events;

/// <summary>
/// The backend's consumer of the state changes, action lists and connectors agents report. It listens on the events
/// channel, which keeps every report in order, and records them one at a time: printers through
/// <see cref="PrinterStateService"/>, connectors in <see cref="AgentConnectors"/>. Clients are told about changed
/// connectors from here, only after they are kept, or a client could read the old ones and not be told again.
/// </summary>
public sealed class PrinterStateRecorder
{
    /// <summary>How often a report is tried when something else saves the same print job meanwhile.</summary>
    private const int RecordAttempts = 3;

    private readonly AgentConnectors _connectors;
    private readonly IAgentLink _link;
    private readonly ILogger<PrinterStateRecorder> _logger;
    private readonly IMessagePublisher _publisher;
    private readonly IServiceScopeFactory _scopes;
    private AgentNotificationSubscription? _subscription;

    public PrinterStateRecorder(
        IAgentLink link,
        IServiceScopeFactory scopes,
        AgentConnectors connectors,
        IMessagePublisher publisher,
        ILogger<PrinterStateRecorder>? logger = null)
    {
        _link = link;
        _scopes = scopes;
        _connectors = connectors;
        _publisher = publisher;
        _logger = logger ?? NullLogger<PrinterStateRecorder>.Instance;
    }

    /// <summary>Starts listening to the agents.</summary>
    /// <returns>Dispose it to stop.</returns>
    public IDisposable Start()
    {
        var subscription = _link.Subscribe(AgentNotificationChannel.Events);
        _subscription = subscription;
        return subscription;
    }

    /// <summary>Records what arrives until cancelled or until listening stops.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var subscription = _subscription ?? throw new InvalidOperationException("Call Start before RunAsync.");
        try
        {
            while (await subscription.Reader.WaitToReadAsync(cancellationToken))
            {
                await RecordQueuedAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Records what has arrived so far.</summary>
    public async Task RecordQueuedAsync(CancellationToken cancellationToken)
    {
        if (_subscription is not { } subscription)
        {
            return;
        }

        while (subscription.Reader.TryRead(out var envelope))
        {
            if (envelope.Notification is not (PrinterStateChanged or PrinterActionsOffered or ConnectorsChanged))
            {
                continue;
            }

            try
            {
                if (envelope.Notification is ConnectorsChanged changed)
                {
                    RecordConnectors(envelope.AgentId, changed);
                }
                else
                {
                    await RecordAsync(envelope, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // One report that cannot be recorded must not stop the ones after it.
                _logger.LogError(ex, "Could not record {Notification} from agent {AgentId}",
                    envelope.Notification.GetType().Name, envelope.AgentId);
            }
        }
    }

    private void RecordConnectors(Guid agentId, ConnectorsChanged changed)
    {
        if (_connectors.Report(agentId, changed.Connectors))
        {
            _publisher.Publish(new AgentConnectorsChanged(agentId));
        }
    }

    // A picture or file details can be saved to the same job between the read and the save here. A lost report would
    // leave the job with the wrong outcome or end, so it is read and applied again.
    private async Task RecordAsync(AgentNotificationEnvelope envelope, CancellationToken cancellationToken)
    {
        var startMatch = new PrintStartMatch();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var states = scope.ServiceProvider.GetRequiredService<PrinterStateService>();
                if (envelope.Notification is PrinterStateChanged change)
                {
                    await states.RecordStateChange(envelope.AgentId, change, startMatch, cancellationToken);
                }
                else
                {
                    await states.RecordOfferedActions(envelope.AgentId, (PrinterActionsOffered)envelope.Notification, cancellationToken);
                }

                return;
            }
            catch (ConflictException) when (attempt < RecordAttempts)
            {
            }
        }
    }
}
