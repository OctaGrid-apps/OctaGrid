using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Local;
using OctaGrid.Data;
using OctaGrid.Data.Sqlite;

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
