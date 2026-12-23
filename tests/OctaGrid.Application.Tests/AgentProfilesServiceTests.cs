using OctaGrid.Application.Agents;
using OctaGrid.Application.Services;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Agents;

namespace OctaGrid.Application.Tests;

public sealed class AgentProfilesServiceTests : IDisposable
{
    private readonly AgentLinkFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task An_agent_is_sent_its_enabled_printers_with_their_secrets_and_which_are_disabled()
    {
        var enabled = await _fixture.CreatePrinter();
        var disabled = await _fixture.CreatePrinter(enabled: false);
        var unassigned = await _fixture.CreatePrinter();
        _fixture.UnassignPrinter(unassigned.Id);

        await using var context = _fixture.NewContext();
        await new AgentProfilesService(_fixture.Profiles(context), _fixture.Link, new AgentPushGate()).Push(_fixture.AgentId, CancellationToken.None);

        var (agentId, request) = Assert.Single(_fixture.Link.Sent);
        Assert.Equal(_fixture.AgentId, agentId);
        var apply = Assert.IsType<ApplyPrinterProfilesRequest>(request);
        var profile = Assert.Single(apply.Profiles);
        Assert.Equal(enabled.Id, profile.PrinterId);
        Assert.Equal("123456", profile.Get("apiKey"));
        Assert.Equal([disabled.Id], apply.DisabledPrinterIds);
    }

    [Fact]
    public async Task An_agent_without_printers_is_sent_an_empty_set_so_it_lets_go_of_the_old_ones()
    {
        await using var context = _fixture.NewContext();
        await new AgentProfilesService(_fixture.Profiles(context), _fixture.Link, new AgentPushGate()).Push(_fixture.AgentId, CancellationToken.None);

        Assert.Empty(Assert.IsType<ApplyPrinterProfilesRequest>(Assert.Single(_fixture.Link.Sent).Request).Profiles);
    }

    [Fact]
    public async Task An_agent_that_connects_is_sent_a_set_it_already_confirmed_but_a_change_that_keeps_it_sends_nothing()
    {
        await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        var service = new AgentProfilesService(_fixture.Profiles(context), _fixture.Link, new AgentPushGate());

        await service.PushIfChanged(_fixture.AgentId, CancellationToken.None);
        await service.PushIfChanged(_fixture.AgentId, CancellationToken.None);
        Assert.Single(_fixture.Link.Sent);

        await service.Push(_fixture.AgentId, CancellationToken.None);
        Assert.Equal(2, _fixture.Link.Sent.Count);
    }

    [Fact]
    public async Task After_a_failed_send_the_set_confirmed_before_it_is_sent_again()
    {
        var token = TestContext.Current.CancellationToken;
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        var service = new AgentProfilesService(_fixture.Profiles(context), _fixture.Link, new AgentPushGate());
        await service.PushIfChanged(_fixture.AgentId, token);

        // The reply is lost, so the agent may have applied the set without the printer.
        await SetEnabled(false);
        _fixture.Link.CancelledAfterSending = typeof(ApplyPrinterProfilesRequest);
        await Assert.ThrowsAsync<OperationCanceledException>(() => service.PushIfChanged(_fixture.AgentId, token));
        _fixture.Link.CancelledAfterSending = null;
        await SetEnabled(true);

        await service.PushIfChanged(_fixture.AgentId, token);

        Assert.Equal([1, 0, 1], _fixture.Link.Sent.Select(s => Assert.IsType<ApplyPrinterProfilesRequest>(s.Request).Profiles.Count));

        async Task SetEnabled(bool enabled)
        {
            await using var userContext = _fixture.NewContext();
            await _fixture.Printers(userContext).SetEnabled(_fixture.UserId, printer.Id, enabled, token);
        }
    }

    [Fact]
    public async Task Of_two_overlapping_sends_the_agent_keeps_the_newer_set()
    {
        var token = TestContext.Current.CancellationToken;
        var printer = await _fixture.CreatePrinter(enabled: false);
        var link = new SlowFirstLink();
        var gate = new AgentPushGate();
        await using var context = _fixture.NewContext();
        await using var otherContext = _fixture.NewContext();
        var first = new AgentProfilesService(_fixture.Profiles(context), link, gate).Push(_fixture.AgentId, token);
        await link.FirstArrived.WaitAsync(token);

        await using (var userContext = _fixture.NewContext())
        {
            await _fixture.Printers(userContext).SetEnabled(_fixture.UserId, printer.Id, true, token);
        }

        var second = new AgentProfilesService(_fixture.Profiles(otherContext), link, gate).Push(_fixture.AgentId, token);
        link.ReleaseFirst();
        await Task.WhenAll(first, second);

        Assert.Equal([printer.Id], link.Applied[^1].Profiles.Select(p => p.PrinterId));
    }

    /// <summary>An agent link on which the first request takes until the test lets it through.</summary>
    private sealed class SlowFirstLink : IAgentLink
    {
        private readonly TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new();

        /// <summary>What the agent applied, in order.</summary>
        public List<ApplyPrinterProfilesRequest> Applied { get; } = [];

        public Task FirstArrived => _arrived.Task;

        public void ReleaseFirst() => _released.SetResult();

        public AgentConnectionState GetConnectionState(Guid agentId) => AgentConnectionState.Online;

        public async Task<TReply> SendAsync<TReply>(Guid agentId, AgentRequest<TReply> request, CancellationToken cancellationToken)
            where TReply : AgentReply
        {
            if (_arrived.TrySetResult())
            {
                await _released.Task;
            }

            Applied.Add(Assert.IsType<ApplyPrinterProfilesRequest>(request));
            return (TReply)(AgentReply)new AgentAck();
        }

        public AgentNotificationSubscription Subscribe(AgentNotificationChannel channel) => throw new NotSupportedException();
    }
}
