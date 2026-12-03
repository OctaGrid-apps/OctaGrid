using Microsoft.EntityFrameworkCore;
using OctaGrid.Application.Authorization;
using OctaGrid.Application.Services;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Application.Tests;

/// <summary>A workspace is returned with what the asking user may do in it, taken from the role table.</summary>
public sealed class WorkspacesServiceTests : IDisposable
{
    private readonly AgentLinkFixture _fixture = new();
    private readonly RolePermissionPolicy _policy = new();

    public void Dispose() => _fixture.Dispose();

    private static WorkspacesService NewService(OctaGridContext context) =>
        new(context, TestAccess.For(context));

    [Theory]
    [InlineData(Role.Reader)]
    [InlineData(Role.Operator)]
    [InlineData(Role.Admin)]
    [InlineData(Role.Owner)]
    public async Task A_workspace_is_listed_with_what_the_members_role_allows(Role role)
    {
        var userId = _fixture.AddMember(role);

        await using var context = _fixture.NewContext();
        var service = NewService(context);
        var listed = Assert.Single(await service.GetList(userId, CancellationToken.None));
        var summary = Assert.Single(await service.GetSummary(userId, CancellationToken.None));

        var expected = _policy.For(role).Order().ToList();
        Assert.Equal(expected, listed.Permissions);
        Assert.Equal(expected, summary.Permissions);
    }

    [Fact]
    public async Task Whoever_creates_a_workspace_may_do_everything_in_it()
    {
        await using var context = _fixture.NewContext();
        var created = await NewService(context).Create(_fixture.UserId, new CreateWorkspaceRequest("Mine"), CancellationToken.None);

        Assert.Equal(Enum.GetValues<Permission>(), created.Permissions);
    }

    [Fact]
    public async Task A_new_workspace_and_its_owner_are_stamped_with_the_clock()
    {
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var clock = new FixedClock(now);

        await using var context = _fixture.NewContext(time: clock);
        var created = await new WorkspacesService(context, TestAccess.For(context), clock)
            .Create(_fixture.UserId, new CreateWorkspaceRequest("Mine"), CancellationToken.None);

        await using var read = _fixture.NewContext();
        var workspace = await read.Workspaces
            .Include(w => w.Members)
            .SingleAsync(w => w.Id == created.Id, TestContext.Current.CancellationToken);

        Assert.Equal(now, workspace.CreatedAt);
        Assert.Equal(now, workspace.UpdatedAt);
        Assert.Equal(now, Assert.Single(workspace.Members).JoinedAt);
    }

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedClock(DateTimeOffset now)
        {
            _now = now;
        }

        public override DateTimeOffset GetUtcNow() => _now;
    }

    [Fact]
    public async Task A_renamed_workspace_comes_back_with_the_users_permissions()
    {
        await using var context = _fixture.NewContext();
        var updated = await NewService(context)
            .Update(_fixture.UserId, _fixture.WorkspaceId, new UpdateWorkspaceRequest("Renamed"), CancellationToken.None);

        Assert.Equal("Renamed", updated.Name);
        Assert.Equal(Enum.GetValues<Permission>(), updated.Permissions);
    }

    [Fact]
    public async Task A_listed_workspace_carries_the_version_of_the_workspace_not_of_the_membership()
    {
        await using var context = _fixture.NewContext();
        var service = NewService(context);
        var updated = await service.Update(_fixture.UserId, _fixture.WorkspaceId, new UpdateWorkspaceRequest("Renamed"), CancellationToken.None);

        var listed = Assert.Single(await service.GetList(_fixture.UserId, CancellationToken.None));

        Assert.Equal(updated.Version, listed.Version);
    }
}
