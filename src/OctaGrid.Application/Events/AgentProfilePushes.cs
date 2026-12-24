using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Services;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.Events;

/// <summary>
/// Sends agents their printers after a saved change, apart from the outbox, because an agent can take long to answer.
/// Unlike a <see cref="BackgroundQueue{TKey}"/>, agents do not wait for each other, and requests for an agent that is
/// still being sent its printers become one more send. A send that fails goes to <see cref="AgentProfileRetries"/>. A
/// restart forgets what is waiting: an agent gets the complete set when it connects. Every host that runs
/// <see cref="OutboxDispatcher"/> also runs this.
/// </summary>
public sealed class AgentProfilePushes
{
    private readonly Lock _gate = new();
    private readonly ILogger<AgentProfilePushes> _logger;
    private readonly Channel<Guid> _queue = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });
    private readonly HashSet<Guid> _requested = [];
    private readonly AgentProfileRetries _retries;
    private readonly IServiceScopeFactory _scopes;
    private readonly HashSet<Guid> _sending = [];

    public AgentProfilePushes(IServiceScopeFactory scopes, AgentProfileRetries retries, ILogger<AgentProfilePushes>? logger = null)
    {
        _scopes = scopes;
        _retries = retries;
        _logger = logger ?? NullLogger<AgentProfilePushes>.Instance;
    }

    /// <summary>Asks for the agent to be sent its printers as they are saved now or later, and returns at once.</summary>
    public void Request(Guid agentId)
    {
        lock (_gate)
        {
            if (_requested.Add(agentId) && !_sending.Contains(agentId))
            {
                _queue.Writer.TryWrite(agentId);
            }
        }
    }

    /// <summary>
    /// Sends what is requested until cancelled, and returns once no send is left waiting. An agent may still be working on
    /// what it was sent.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var sends = new List<Task>();
        try
        {
            await foreach (var agentId in _queue.Reader.ReadAllAsync(cancellationToken))
            {
                sends.RemoveAll(s => s.IsCompleted);

                // On its own thread, because SQLite's async methods run synchronously.
                sends.Add(Task.Run(() => SendRequestedAsync(agentId, cancellationToken), CancellationToken.None));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }

        await Task.WhenAll(sends);
    }

    /// <summary>Sends what is requested now, one agent after another, and returns. For tests, which do not run the loop.</summary>
    public async Task ProcessPendingAsync(CancellationToken cancellationToken)
    {
        while (_queue.Reader.TryRead(out var agentId))
        {
            await SendRequestedAsync(agentId, cancellationToken);
        }
    }

    private async Task SendRequestedAsync(Guid agentId, CancellationToken cancellationToken)
    {
        while (TakeRequest(agentId))
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<AgentProfilesService>().PushIfChanged(agentId, cancellationToken);
            }
            catch (AgentUnavailableException)
            {
                // Not a failure to retry: the agent gets the complete set when it connects.
                _logger.LogInformation("Agent {AgentId} is not connected; it gets its printers when it connects", agentId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not send agent {AgentId} its printers; it is tried again later", agentId);
                _retries.Schedule(agentId);
            }
        }
    }

    // The request is taken before the printers are read, so a change saved after the read is always sent again.
    private bool TakeRequest(Guid agentId)
    {
        lock (_gate)
        {
            if (_requested.Remove(agentId))
            {
                _sending.Add(agentId);
                return true;
            }

            _sending.Remove(agentId);
            return false;
        }
    }
}
