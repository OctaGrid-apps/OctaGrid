using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Secrets;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Local;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Data.Sqlite;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Agents;

namespace OctaGrid.Client.Desktop.Tests;

/// <summary>Runs Local mode's startup against a database file in a temporary folder.</summary>
public sealed class LocalClientStartupTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "OctaGrid.Tests", Guid.NewGuid().ToString("N"));

    public LocalClientStartupTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        // Pooled connections keep the file open.
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Local_actions_forward_the_displayed_revision_and_toggle_to_the_assigned_agent()
    {
        var token = TestContext.Current.CancellationToken;
        var link = new ActionLink();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ICurrentUserAccessor, FakeCurrentUser>();
        services.AddSingleton<ISecretKeySource, UnusedKey>();
        services.AddOctaGridClientLocal(() => new LocalModeDataPaths(Path.Combine(_folder, "octagrid.db"), _folder, Path.Combine(_folder, "state.json")));
        services.AddSingleton<IAgentLink>(link);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OctaGridContext>();
        var agent = await context.Agents.SingleAsync(token);
        var printer = Printer.Create(agent.WorkspaceId, "Test", "test", new Dictionary<string, string>(), true, agent);
        context.Printers.Add(printer);
        await context.SaveChangesAsync(token);

        var commands = provider.GetRequiredService<IPrinterCommandsClient>();
        var action = Assert.Single((await commands.GetPrinterActionsAsync(printer.Id, token)).Actions);
        var run = new PrinterActionRun(action.Id, new Dictionary<string, string>(), true) { ConfirmedRevision = action.ConfirmationRevision };
        await commands.RunPrinterActionAsync(printer.Id, run, token);

        var (agentId, request) = Assert.Single(link.Sent);
        Assert.Equal(agent.Id, agentId);
        Assert.Equal(printer.Id, request.PrinterId);
        Assert.Equal(ActionLink.Revision, request.Run.ConfirmedRevision);
        Assert.True(request.Run.On);
    }

    private sealed class UnusedKey : ISecretKeySource
    {
        public byte[] GetOrCreateKey() => throw new NotSupportedException();
    }

    private sealed class ActionLink : IAgentLink
    {
        public static readonly string Revision = "v1:" + new string('C', 64);
        public List<(Guid AgentId, RunConfirmedPrinterActionRequest Request)> Sent { get; } = [];

        public AgentConnectionState GetConnectionState(Guid agentId) => AgentConnectionState.Online;

        public Task<TReply> SendAsync<TReply>(Guid agentId, AgentRequest<TReply> request, CancellationToken cancellationToken)
            where TReply : AgentReply
        {
            if (request is GetPrinterActionsRequest)
            {
                var action = new PrinterActionDescriptor("light", "Light", PrinterActionKind.Toggle, PrinterActionDanger.Low, [UniversalPrinterState.Idle])
                {
                    ConfirmationRevision = Revision,
                };
                return Task.FromResult((TReply)(AgentReply)new PrinterActionsReply([action]));
            }

            Sent.Add((agentId, Assert.IsType<RunConfirmedPrinterActionRequest>(request)));
            return Task.FromResult((TReply)(AgentReply)new AgentAck());
        }

        public AgentNotificationSubscription Subscribe(AgentNotificationChannel channel) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Startup_provisions_the_local_user_workspace_and_agent_once()
    {
        var first = await StartAsync();
        var second = await StartAsync();

        Assert.Equal(first, second);

        await using var services = NewServices();
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OctaGridContext>();
        var user = Assert.Single(await context.Users.ToListAsync(TestContext.Current.CancellationToken));
        var workspace = Assert.Single(await context.Workspaces.Include(w => w.Dashboards).ToListAsync(TestContext.Current.CancellationToken));
        var agent = Assert.Single(await context.Agents.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal((user.Id, agent.Id), first);
        Assert.Equal(workspace.Id, agent.WorkspaceId);
        Assert.NotEmpty(workspace.Dashboards);
    }

    /// <summary>Starts Local mode in a new container, as a new app start does; returns the user and agent it chose.</summary>
    private async Task<(Guid UserId, Guid AgentId)> StartAsync()
    {
        await using var services = NewServices();
        var currentUser = new FakeCurrentUser();
        var localAgent = new LocalAgent();
        var startup = new LocalClientStartup(services.GetRequiredService<IServiceScopeFactory>(), localAgent, currentUser);

        await startup.PrepareAsync(TestContext.Current.CancellationToken);

        return (currentUser.GetCurrentUserId()!.Value, localAgent.Id);
    }

    private ServiceProvider NewServices()
    {
        var services = new ServiceCollection();
        services.AddOctaGridSqlite(() => Path.Combine(_folder, "octagrid.db"));
        return services.BuildServiceProvider();
    }

    private sealed class FakeCurrentUser : ICurrentUserAccessor
    {
        private Guid? _userId;

        public void Clear() => _userId = null;

        public Guid? GetCurrentUserId() => _userId;

        public void SetCurrentUserId(Guid userId) => _userId = userId;
    }
}
