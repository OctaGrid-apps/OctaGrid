using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Agent.Core.Link;
using OctaGrid.Application.Agents;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Agents;

namespace OctaGrid.Client.Local;

/// <summary>
/// The link to the agent that runs in this process. It passes the same messages a network link would, without
/// serializing them: a request goes straight to the agent's <see cref="AgentRequestDispatcher"/> and what the
/// agent reports comes back through <see cref="AgentRequestDispatcher.Connect"/>. Like a network link, it lets requests
/// through only after the agent's handshake was accepted; the in-process agent is there from the start, so the
/// handshake happens on first use.
/// </summary>
internal sealed class InProcessAgentLink : IAgentLink
{
    // How long a connector that blocks in one print command keeps the printer's next one, such as a stop, from beginning.
    private static readonly TimeSpan BlockedLimit = TimeSpan.FromSeconds(1);

    private readonly AgentRequestDispatcher _dispatcher;
    private readonly AgentNotificationFanOut _fanOut = new();
    private readonly LocalAgent _localAgent;
    private readonly ILogger<InProcessAgentLink> _logger;
    private readonly Lock _lock = new();

    // Per printer, for its last print command. Turn: it has its thread. Begun: the connector has it and gave the thread back.
    private readonly Dictionary<Guid, (Task Turn, Task Begun)> _lastPrintCommand = [];
    private readonly TaskScheduler _threads;
    private readonly TimeProvider _time;
    private AgentConnectionState? _state;

    public InProcessAgentLink(
        AgentRequestDispatcher dispatcher,
        LocalAgent localAgent,
        TimeProvider? time = null,
        ILogger<InProcessAgentLink>? logger = null,
        TaskScheduler? threads = null)
    {
        _dispatcher = dispatcher;
        _localAgent = localAgent;
        _threads = threads ?? TaskScheduler.Default;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<InProcessAgentLink>.Instance;
    }

    public AgentConnectionState GetConnectionState(Guid agentId) =>
        // Only the local agent runs in this process; any other agent is never connected here.
        agentId == _localAgent.KnownId ? Connect(agentId) : AgentConnectionState.Offline;

    public async Task<TReply> SendAsync<TReply>(Guid agentId, AgentRequest<TReply> request, CancellationToken cancellationToken)
        where TReply : AgentReply
    {
        ArgumentNullException.ThrowIfNull(request);

        var state = GetConnectionState(agentId);
        if (state != AgentConnectionState.Online)
        {
            throw AgentHandshake.Unavailable(agentId, state);
        }

        var envelope = new AgentRequestEnvelope(agentId, Guid.NewGuid(), request);

        // On its own thread, because a connector may block before its first await and its deadline would never start. A
        // request without a deadline starts here instead: console commands are sent without waiting for the one before,
        // and must reach the printer in the order they were typed.
        var inOrder = AgentRequestDeadline.For(request) == Timeout.InfiniteTimeSpan;
        var answer = await AgentRequestDeadline.SendAsync(
            envelope,
            _time,
            token => inOrder ? _dispatcher.DispatchAsync(envelope, token)
                : PrinterOfPrintCommand(request) is { } printerId ? DispatchPrintCommandAsync(printerId, envelope, token)
                : Task.Run(() => _dispatcher.DispatchAsync(envelope, token), token),
            cancellationToken);
        if (answer.Error is { } error)
        {
            throw error.ToException();
        }

        // The dispatcher answers every request with the reply type the request names; anything else is a bug in it.
        return answer.Reply as TReply
            ?? throw new InvalidOperationException(
                $"The agent answered {request.GetType().Name} with {answer.Reply?.GetType().Name ?? "nothing"} instead of {typeof(TReply).Name}.");
    }

    public AgentNotificationSubscription Subscribe(AgentNotificationChannel channel) => _fanOut.Subscribe(channel);

    private static Guid? PrinterOfPrintCommand(AgentRequest request) => request switch
    {
        StartPrintRequest r => r.PrinterId,
        HomePrinterRequest r => r.PrinterId,
        MovePrinterRequest r => r.PrinterId,
        SetTemperatureRequest r => r.PrinterId,
        ExtrudeFilamentRequest r => r.PrinterId,
        EditFilamentRequest r => r.PrinterId,
        PausePrintRequest r => r.PrinterId,
        ResumePrintRequest r => r.PrinterId,
        StopPrintRequest r => r.PrinterId,
        _ => null,
    };

    // On its own thread like any request with a deadline, but not before the printer's print command before it has begun:
    // two threads could otherwise give the connector a stop ahead of the start it is meant to stop.
    private async Task<AgentReplyEnvelope> DispatchPrintCommandAsync(Guid printerId, AgentRequestEnvelope envelope, CancellationToken cancellationToken)
    {
        var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var begun = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        (Task Turn, Task Begun) before;
        lock (_lock)
        {
            before = _lastPrintCommand.GetValueOrDefault(printerId, (Task.CompletedTask, Task.CompletedTask));
            _lastPrintCommand[printerId] = (turn.Task, begun.Task);
        }

        try
        {
            // The limit counts from when the command before got its thread, however long that took. Counted from sending, it
            // would end for all commands behind a blocked one at once, and they would begin in any order.
            await before.Turn.ConfigureAwait(false);
            await before.Begun.WaitAsync(BlockedLimit, _time, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            // Not back on the caller's queue: while that is busy, the deadline would miss an answer that came in time.
            return await Task.Factory.StartNew(
                () =>
                {
                    turn.TrySetResult();
                    try
                    {
                        return _dispatcher.DispatchAsync(envelope, cancellationToken);
                    }
                    finally
                    {
                        begun.TrySetResult();
                    }
                },
                cancellationToken,
                TaskCreationOptions.DenyChildAttach,
                _threads).Unwrap().ConfigureAwait(false);
        }
        finally
        {
            turn.TrySetResult();
            begun.TrySetResult();
        }
    }

    // The same handshake a remote agent goes through, once. Agent and app are built together here, so it is always
    // accepted in practice; it still runs, so the verdict a remote agent gets is the one this agent gets.
    private AgentConnectionState Connect(Guid agentId)
    {
        lock (_lock)
        {
            if (_state is { } known)
            {
                return known;
            }

            var hello = AgentRequestDispatcher.Hello(agentId);
            var result = AgentHandshake.Answer(hello);
            if (result.Status == AgentHelloStatus.Accepted)
            {
                _logger.LogInformation("Local agent {AgentId} {AgentVersion} connected with protocol {ProtocolVersion}",
                    agentId, hello.AgentVersion, hello.ProtocolVersion);

                // Never disposed: both sides live for the whole process. The fan-out only queues, so the agent never
                // waits for a listener.
                _dispatcher.Connect(notification => _fanOut.Publish(new AgentNotificationEnvelope(agentId, notification)));
            }
            else
            {
                _logger.LogWarning("Local agent {AgentId} {AgentVersion} was not accepted: {Status} (agent protocol {AgentProtocol}, app protocol {AppProtocol})",
                    agentId, hello.AgentVersion, result.Status, hello.ProtocolVersion, result.ProtocolVersion);
            }

            var state = AgentHandshake.ToConnectionState(result.Status);
            _state = state;
            return state;
        }
    }
}
