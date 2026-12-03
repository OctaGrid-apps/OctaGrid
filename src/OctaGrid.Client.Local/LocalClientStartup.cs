using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Data.Sqlite;

namespace OctaGrid.Client.Local;

/// <summary>
/// Gets Local mode ready: applies the database migrations, then provisions the local user, a workspace for it and the
/// in-process agent's row, and tells <see cref="LocalAgent"/> which agent that is.
/// </summary>
internal sealed class LocalClientStartup : IClientStartup
{
    private readonly ICurrentUserAccessor? _currentUser;
    private readonly LocalAgent _localAgent;
    private readonly ILogger<LocalClientStartup> _logger;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;

    public LocalClientStartup(
        IServiceScopeFactory scopes,
        LocalAgent localAgent,
        ICurrentUserAccessor? currentUser = null,
        TimeProvider? time = null,
        ILogger<LocalClientStartup>? logger = null)
    {
        _scopes = scopes;
        _localAgent = localAgent;
        _currentUser = currentUser;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<LocalClientStartup>.Instance;
    }

    // Microsoft.Data.Sqlite runs its async methods synchronously, so the work moves off the caller's (UI) thread.
    public Task PrepareAsync(CancellationToken cancellationToken) =>
        Task.Run(() => PrepareDatabaseAsync(cancellationToken), cancellationToken);

    private async Task PrepareDatabaseAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OctaGridContext>();

        _logger.LogInformation("Applying database migrations");
        await context.MigrateSqliteAsync(cancellationToken);
        _logger.LogInformation("Database migrations applied");

        var userId = await EnsureLocalUserAsync(context, cancellationToken);
        _currentUser?.SetCurrentUserId(userId);

        var workspaceIds = await EnsureWorkspaceAsync(context, userId, cancellationToken);
        _localAgent.Set(await EnsureLocalAgentAsync(context, workspaceIds, cancellationToken));

        await EnsureDashboardsAsync(context, cancellationToken);
    }

    private async Task<Guid> EnsureLocalUserAsync(OctaGridContext context, CancellationToken cancellationToken)
    {
        var user = await context.Users.FirstOrDefaultAsync(User.WithLogin(LocalUser.Issuer, LocalUser.Subject), cancellationToken);
        if (user is not null)
        {
            return user.Id;
        }

        user = User.Create(LocalUser.Identity.Name, LocalUser.Identity.Email);
        user.AddLogin(LocalUser.Issuer, LocalUser.Subject);
        context.Users.Add(user);
        await context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Provisioned the local user {UserId}", user.Id);
        return user.Id;
    }

    /// <summary>The ids of the local user's workspaces, oldest first, after creating one if the user had none.</summary>
    private async Task<List<Guid>> EnsureWorkspaceAsync(OctaGridContext context, Guid userId, CancellationToken cancellationToken)
    {
        var workspaceIds = await context.WorkspaceMembers
            .Where(m => m.UserId == userId)
            // Ids are version 7 GUIDs, so they sort by creation time; SQLite cannot sort DateTimeOffset columns.
            .OrderBy(m => m.WorkspaceId)
            .Select(m => m.WorkspaceId)
            .ToListAsync(cancellationToken);

        if (workspaceIds.Count == 0)
        {
            var workspace = Workspace.Create("Default", userId, _time.GetUtcNow());
            context.Workspaces.Add(workspace);
            await context.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Provisioned default workspace {WorkspaceId} for local user {UserId}", workspace.Id, userId);
            workspaceIds.Add(workspace.Id);
        }

        return workspaceIds;
    }

    /// <summary>
    /// The in-process agent's row, created if missing, so printers can be assigned to it like to any other agent.
    /// Local mode has one agent: the first one of the user's workspaces.
    /// </summary>
    private async Task<Guid> EnsureLocalAgentAsync(OctaGridContext context, List<Guid> workspaceIds, CancellationToken cancellationToken)
    {
        var agentId = await context.Agents
            .Where(a => workspaceIds.Contains(a.WorkspaceId))
            // Ids are version 7 GUIDs, so they sort by creation time; SQLite cannot sort DateTimeOffset columns.
            .OrderBy(a => a.Id)
            .Select(a => (Guid?)a.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (agentId is { } existing)
        {
            return existing;
        }

        // Qualified: inside OctaGrid.* a bare Agent is the OctaGrid.Agent namespace.
        var agent = new OctaGrid.Data.Models.Agent
        {
            Name = "Local",
            WorkspaceId = workspaceIds[0],
            Status = new AgentStatus { State = AgentState.Active, ActivatedAt = _time.GetUtcNow() },
        };
        context.Agents.Add(agent);
        await context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Provisioned local agent {AgentId} in workspace {WorkspaceId}", agent.Id, agent.WorkspaceId);
        return agent.Id;
    }

    private async Task EnsureDashboardsAsync(OctaGridContext context, CancellationToken cancellationToken)
    {
        var workspacesWithoutDashboards = await context.Workspaces
            .Include(w => w.Dashboards)
            .Where(w => !w.Dashboards.Any())
            .ToListAsync(cancellationToken);

        if (workspacesWithoutDashboards.Count == 0)
        {
            return;
        }

        foreach (var workspace in workspacesWithoutDashboards)
        {
            workspace.EnsureDashboard();
        }

        await context.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Provisioned a default dashboard in {Count} workspace(s) that had none", workspacesWithoutDashboards.Count);
    }
}
