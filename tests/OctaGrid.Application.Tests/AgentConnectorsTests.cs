using OctaGrid.Application.Agents;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;

namespace OctaGrid.Application.Tests;

/// <summary>The backend keeps what each agent described last and asks an agent only while it knows nothing.</summary>
public sealed class AgentConnectorsTests : IDisposable
{
    private readonly AgentLinkFixture _fixture = new();

    public AgentConnectorsTests()
    {
        _fixture.ForgetConnectors();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private AgentConnectors Connectors => _fixture.Connectors;

    public void Dispose() => _fixture.Dispose();

    private static ConnectorDescriptor Connector(string version) =>
        new("acme.printer", "Acme", version, "Acme", ConnectorCapabilities.None, []);

    private int Asked() => _fixture.Link.Sent.Count(s => s.Request is GetConnectorsRequest);

    private PrinterCommandsService Commands(Data.OctaGridContext context) =>
        new(TestAccess.For(context), AgentLinkFixture.Routing(context), _fixture.Secrets(context), _fixture.Link, Connectors, new PrintStartRecords(context));

    [Fact]
    public async Task An_agent_is_asked_once()
    {
        _fixture.Link.Connectors.Add(Connector("1.0.0"));

        await Connectors.GetAsync(_fixture.AgentId, Token);
        var again = await Connectors.GetAsync(_fixture.AgentId, Token);

        Assert.Equal("1.0.0", Assert.Single(again).Version);
        Assert.Equal(1, Asked());
    }

    [Fact]
    public async Task An_agent_that_reported_its_connectors_is_not_asked()
    {
        Connectors.Report(_fixture.AgentId, [Connector("2.0.0")]);

        Assert.Equal("2.0.0", Assert.Single(await Connectors.GetAsync(_fixture.AgentId, Token)).Version);
        Assert.Equal(0, Asked());
    }

    [Fact]
    public async Task A_report_that_arrives_while_the_agent_is_asked_wins_over_the_answer()
    {
        var answers = new TaskCompletionSource();
        _fixture.Link.AnswersAfter[_fixture.AgentId] = answers.Task;
        _fixture.Link.Connectors.Add(Connector("1.0.0"));

        var asking = Connectors.GetAsync(_fixture.AgentId, Token);
        Connectors.Report(_fixture.AgentId, [Connector("2.0.0")]);
        answers.SetResult();

        Assert.Equal("2.0.0", Assert.Single(await asking).Version);
        Assert.Equal("2.0.0", Assert.Single(await Connectors.GetAsync(_fixture.AgentId, Token)).Version);
    }

    [Fact]
    public async Task What_an_offline_agent_described_is_found_but_not_relied_on()
    {
        Connectors.Report(_fixture.AgentId, [Connector("1.0.0")]);
        _fixture.Link.Unreachable.Add(_fixture.AgentId);

        Assert.Equal("1.0.0", Assert.Single((await Connectors.FindAsync(_fixture.AgentId, Token))!).Version);
        await Assert.ThrowsAsync<AgentUnavailableException>(() => Connectors.GetAsync(_fixture.AgentId, Token));
    }

    [Fact]
    public void Clients_are_told_of_a_report_only_when_it_differs_from_the_one_before()
    {
        Assert.True(Connectors.Report(_fixture.AgentId, [Connector("1.0.0")]));
        Assert.False(Connectors.Report(_fixture.AgentId, [Connector("1.0.0")]));
        Assert.True(Connectors.Report(_fixture.AgentId, []));
    }

    [Fact]
    public async Task A_report_equal_to_an_answer_is_still_told_to_clients()
    {
        _fixture.Link.Connectors.Add(Connector("1.0.0"));
        await Connectors.GetAsync(_fixture.AgentId, Token);

        Assert.True(Connectors.Report(_fixture.AgentId, [Connector("1.0.0")]));
    }

    [Fact]
    public async Task A_workspace_is_read_at_once_with_offline_unknown_and_foreign_agents()
    {
        var offline = _fixture.AddAgent();
        var unknown = _fixture.AddAgent();
        var foreign = _fixture.AddForeignAgent();
        _fixture.Link.Connectors.Add(Connector("1.0.0"));
        Connectors.Report(offline, [Connector("0.9.0")]);
        Connectors.Report(foreign, [Connector("3.0.0")]);
        _fixture.Link.Unreachable.UnionWith([offline, unknown]);

        await using var context = _fixture.NewContext();
        var agents = (await Commands(context).GetWorkspaceConnectors(_fixture.UserId, _fixture.WorkspaceId, Token))
            .ToDictionary(a => a.AgentId, a => a.Connectors);

        Assert.Equal(3, agents.Count);
        Assert.Equal("1.0.0", Assert.Single(agents[_fixture.AgentId]!).Version);
        Assert.Equal("0.9.0", Assert.Single(agents[offline]!).Version);
        Assert.Null(agents[unknown]);
    }

    [Fact]
    public async Task Reading_a_workspace_of_a_hundred_agents_that_reported_asks_none_of_them()
    {
        Connectors.Report(_fixture.AgentId, []);
        for (var i = 1; i < 100; i++)
        {
            Connectors.Report(_fixture.AddAgent(), [Connector("1.0.0")]);
        }

        await using var context = _fixture.NewContext();
        var agents = await Commands(context).GetWorkspaceConnectors(_fixture.UserId, _fixture.WorkspaceId, Token);

        Assert.Equal(100, agents.Count);
        Assert.All(agents, a => Assert.NotNull(a.Connectors));
        Assert.Empty(_fixture.Link.Sent);
    }
}
