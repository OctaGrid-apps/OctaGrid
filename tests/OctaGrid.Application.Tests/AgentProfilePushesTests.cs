using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Events;
using OctaGrid.Application.Services;
using OctaGrid.Application.Telemetry;
using OctaGrid.Data;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Application.Tests;

/// <summary>What a saved printer change sends to agents, and that waiting for an agent holds up nothing else.</summary>
public sealed class AgentProfilePushesTests : IAsyncDisposable
{
    // Only bounds a test that fails by waiting forever.
    private static readonly TimeSpan Patient = TimeSpan.FromSeconds(20);

    private readonly AgentLinkFixture _fixture = new();
    private readonly HoldingLink _link = new();
    private readonly RecordingPublisher _published = new();
    private readonly ServiceProvider _services;
    private int _profileReads;

    public AgentProfilePushesTests()
    {
        _services = new ServiceCollection()
            .AddScoped(_ => _fixture.NewContext())
            .AddScoped(sp =>
            {
                Interlocked.Increment(ref _profileReads);
                return _fixture.Profiles(sp.GetRequiredService<OctaGridContext>());
            })
            .AddScoped<AgentProfilesService>()
            .AddScoped<IDomainEventHandler, EntityChangePublisher>()
            .AddScoped<IDomainEventHandler, AgentProfilesPublisher>()
            .AddSingleton<IAgentLink>(_link)
            .AddSingleton<IMessagePublisher>(_published)
            .AddSingleton<AgentPushGate>()
            .AddSingleton<AgentProfilePushes>()
            .AddSingleton<AgentProfileRetries>()
            .AddSingleton<OutboxDispatcher>()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        _fixture.Dispose();
    }

    [Fact]
    public async Task An_agent_that_never_answers_does_not_hold_up_later_events()
    {
        await _fixture.CreatePrinter();
        _link.Hold(_fixture.AgentId);
        await ChangeAsync(context => context.Workspaces.Single().Rename("Renamed"));

        await DispatchAsync();

        Assert.Contains(_published.Messages, m => m.EntityType == EntityTypes.Workspace);

        // Only now: the fixture's contexts share one connection, which two threads must not use at once.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var running = Pushes.RunAsync(stop.Token);
        Assert.Equal(_fixture.AgentId, await _link.NextArrivalAsync());
        await stop.CancelAsync();
        await running.WaitAsync(Patient, Token);
    }

    [Fact]
    public async Task An_agent_that_never_answers_does_not_hold_up_another_agent()
    {
        var other = _fixture.AddAgent();
        _link.Hold(_fixture.AgentId);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var running = Pushes.RunAsync(stop.Token);

        Pushes.Request(_fixture.AgentId);
        Assert.Equal(_fixture.AgentId, await _link.NextArrivalAsync());
        Pushes.Request(other);
        Assert.Equal(other, await _link.NextArrivalAsync());

        await stop.CancelAsync();
        await running.WaitAsync(Patient, Token);
        Assert.Equal([other], _link.Applied.Select(a => a.AgentId));
    }

    [Fact]
    public async Task Changes_saved_while_the_agent_is_busy_are_sent_once_with_the_newest_printers()
    {
        _link.Hold(_fixture.AgentId);
        Pushes.Request(_fixture.AgentId);
        var sending = Pushes.ProcessPendingAsync(Token);
        await _link.NextArrivalAsync();

        for (var i = 0; i < 3; i++)
        {
            await _fixture.CreatePrinter();
            Pushes.Request(_fixture.AgentId);
        }

        _link.Release(_fixture.AgentId);
        await sending.WaitAsync(Patient, Token);

        // Counted by reads: a send that is not merged would find the set unchanged and not reach the agent.
        Assert.Equal(2, _profileReads);
        Assert.Equal([0, 3], _link.Applied.Select(a => a.Request.Profiles.Count));
    }

    [Fact]
    public async Task A_renamed_printer_sends_the_agent_nothing_and_a_changed_address_does()
    {
        var printer = await _fixture.CreatePrinter();
        await DeliverAsync();
        Assert.Single(_link.Applied);

        await ChangeAsync(context => context.Printers.Single(p => p.Id == printer.Id).Rename("Renamed"));
        await DeliverAsync();
        Assert.Single(_link.Applied);

        await ChangeAsync(context => context.Printers.Single(p => p.Id == printer.Id).Reconfigure(
            "Renamed", "octagrid.bambu-mqtt", new Dictionary<string, string> { ["url"] = "192.168.1.6" }, enabled: true));
        await DeliverAsync();
        Assert.Equal(2, _link.Applied.Count);
        Assert.Equal("192.168.1.6", Assert.Single(_link.Applied[^1].Request.Profiles).Get("url"));
    }

    private AgentProfilePushes Pushes => _services.GetRequiredService<AgentProfilePushes>();

    private Task DispatchAsync() =>
        _services.GetRequiredService<OutboxDispatcher>().DispatchPendingAsync(Token).WaitAsync(Patient, Token);

    private async Task DeliverAsync()
    {
        await DispatchAsync();
        await Pushes.ProcessPendingAsync(Token);
    }

    private async Task ChangeAsync(Action<OctaGridContext> change)
    {
        await using var context = _fixture.NewContext();
        change(context);
        await context.SaveChangesAsync(Token);
    }

    private sealed class RecordingPublisher : IMessagePublisher
    {
        private readonly ConcurrentQueue<EntityChanged> _messages = new();

        public IReadOnlyCollection<EntityChanged> Messages => _messages;

        public void Publish(AgentConnectorsChanged changed)
        {
        }

        public void Publish(EntityChanged entity) => _messages.Enqueue(entity);
    }

    /// <summary>A link to agents that answer at once, except those held, which answer when released.</summary>
    private sealed class HoldingLink : IAgentLink
    {
        private readonly List<(Guid AgentId, ApplyPrinterProfilesRequest Request)> _applied = [];
        private readonly Channel<Guid> _arrived = Channel.CreateUnbounded<Guid>();
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _held = new();

        /// <summary>What agents answered, in order.</summary>
        public List<(Guid AgentId, ApplyPrinterProfilesRequest Request)> Applied
        {
            get
            {
                lock (_applied)
                {
                    return _applied.ToList();
                }
            }
        }

        /// <summary>The next agent a request reaches, whether or not it answers.</summary>
        public async Task<Guid> NextArrivalAsync() => await _arrived.Reader.ReadAsync(Token).AsTask().WaitAsync(Patient, Token);

        public void Hold(Guid agentId) => _held[agentId] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release(Guid agentId)
        {
            if (_held.TryRemove(agentId, out var held))
            {
                held.SetResult();
            }
        }

        public AgentConnectionState GetConnectionState(Guid agentId) => AgentConnectionState.Online;

        public async Task<TReply> SendAsync<TReply>(Guid agentId, AgentRequest<TReply> request, CancellationToken cancellationToken)
            where TReply : AgentReply
        {
            var apply = Assert.IsType<ApplyPrinterProfilesRequest>(request);
            var held = _held.GetValueOrDefault(agentId)?.Task ?? Task.CompletedTask;
            _arrived.Writer.TryWrite(agentId);
            await held.WaitAsync(cancellationToken);
            lock (_applied)
            {
                _applied.Add((agentId, apply));
            }

            return (TReply)(AgentReply)new AgentAck();
        }

        public AgentNotificationSubscription Subscribe(AgentNotificationChannel channel) => throw new NotSupportedException();
    }
}
