using OctaGrid.Agent.Core;
using OctaGrid.Application;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Events;
using OctaGrid.Application.Services;
using OctaGrid.Client.Contracts;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.Local;

/// <summary>
/// Runs Local mode's background work for the app's lifetime: it listens to the in-process agent, sends it
/// its printers and keeps them current, records print jobs from the states it reports and delivers the saved
/// domain events. Everything goes over the <see cref="IAgentLink"/>; the agent itself
/// is only held here to stop it when the app closes.
/// </summary>
internal sealed class LocalClientRuntime : IClientRuntime
{
    private readonly AgentWorker _agent;
    private readonly BackendRuntime _backend;
    private readonly LocalCalls _calls;
    private readonly LocalAgent _localAgent;
    private readonly LocalAgentNotifications _notifications;
    private readonly AgentProfileRetries _profileRetries;

    public LocalClientRuntime(
        AgentWorker agent,
        BackendRuntime backend,
        LocalAgentNotifications notifications,
        LocalCalls calls,
        LocalAgent localAgent,
        AgentProfileRetries profileRetries)
    {
        _agent = agent;
        _backend = backend;
        _notifications = notifications;
        _calls = calls;
        _localAgent = localAgent;
        _profileRetries = profileRetries;
    }

    // Started on the UI thread. Without this every loop below would resume there, and SQLite's async methods run
    // synchronously, so each delivered event and each printer session started would freeze the window. The token is not
    // passed on: a runtime that is started also stops its agent.
    public Task StartAsync(CancellationToken cancellationToken) =>
        Task.Run(() => RunAsync(cancellationToken), CancellationToken.None);

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        // Listening starts before the agent gets its printers, so nothing reported while they connect is missed.
        using var listening = _notifications.Start();
        using var recording = _backend.Listen();

        // Runs for the app's lifetime and is stopped with the rest however startup ends. Printer changes reach the agent
        // from the outbox (AgentProfilesPublisher, AgentProfilePushes).
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var background = Task.WhenAll(
            _notifications.RunAsync(listening, stopping.Token),
            _backend.RunAsync(stopping.Token));
        try
        {
            // What a server does when an agent connects: the in-process agent is connected from the start.
            var agentId = _localAgent.Id;
            try
            {
                await _calls.RunAsBackend<AgentProfilesService>(profiles => profiles.Push(agentId, cancellationToken));
            }
            catch (AgentTimeoutException)
            {
                // The agent still runs, so the backend goes on and sends the printers again.
                _profileRetries.Schedule(agentId);
            }

            await background;
        }
        finally
        {
            await stopping.CancelAsync();
            try
            {
                await background;
            }
            finally
            {
                // Also after a loop failed: the agent's printer sessions must end with the app.
                await _agent.DisposeAsync();
                // The window stays usable while the sessions end, so a switch can still be made meanwhile.
                await _calls.WhenSavedAsync();
            }
        }
    }
}
