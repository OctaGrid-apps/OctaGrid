using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Data.Sqlite;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.Tests;

/// <summary>
/// The workspace aggregate: what a new workspace starts with, the rules about its members, and the workspace version
/// that keeps two changes made at the same time from both being saved.
/// </summary>
public sealed class WorkspaceAggregateTests : IDisposable
{
    private static readonly DateTimeOffset At = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid OwnerId = Guid.NewGuid();
    private static readonly Guid FirstUserId = Guid.NewGuid();
    private static readonly Guid SecondUserId = Guid.NewGuid();

    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public void Dispose() => _connection.Dispose();

    [Fact]
    public void A_new_workspace_has_its_creator_as_owner()
    {
        var workspace = Workspace.Create("Lab", OwnerId, At);

        var owner = Assert.Single(workspace.Members);
        Assert.Equal(OwnerId, owner.UserId);
        Assert.Equal(Role.Owner, owner.Role);
        Assert.Equal(At, owner.JoinedAt);
    }

    [Fact]
    public void A_user_cannot_be_added_twice()
    {
        var workspace = Workspace.Create("Lab", OwnerId, At);

        Assert.Throws<ValidationException>(() => workspace.AddMember(OwnerId, Role.Reader, At));
    }

    [Fact]
    public async Task Adding_a_member_rotates_the_workspace_version()
    {
        var workspaceId = await SeedAsync();
        var before = await VersionAsync(workspaceId);

        await using (var context = NewContext())
        {
            (await LoadAsync(context, workspaceId)).AddMember(FirstUserId, Role.Reader, At);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(before + 1, await VersionAsync(workspaceId));
    }

    [Fact]
    public async Task A_rename_rotates_the_workspace_version_and_the_same_name_does_not()
    {
        var workspaceId = await SeedAsync();
        var before = await VersionAsync(workspaceId);

        await using (var context = NewContext())
        {
            var workspace = await LoadAsync(context, workspaceId);
            workspace.Rename("Lab");
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            Assert.Equal(before, workspace.Version);

            workspace.Rename("Workshop");
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var check = NewContext();
        var saved = await check.Workspaces.SingleAsync(w => w.Id == workspaceId, TestContext.Current.CancellationToken);
        Assert.Equal(("Workshop", before + 1), (saved.Name, saved.Version));
    }

    [Fact]
    public async Task Two_changes_to_the_members_made_at_the_same_time_cannot_both_be_saved()
    {
        var workspaceId = await SeedAsync();
        await using var first = NewContext();
        await using var second = NewContext();
        var seenByFirst = await LoadAsync(first, workspaceId);
        var seenBySecond = await LoadAsync(second, workspaceId);

        seenByFirst.AddMember(FirstUserId, Role.Reader, At);
        seenBySecond.AddMember(SecondUserId, Role.Reader, At);
        await first.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Reported as an AppException, so the UI can show it and a server can answer 409.
        var conflict = await Assert.ThrowsAsync<ConflictException>(() => second.SaveChangesAsync(TestContext.Current.CancellationToken));
        Assert.Equal("/errors/conflict", conflict.TypeUri);
        Assert.IsType<DbUpdateConcurrencyException>(conflict.InnerException);
        await using var check = NewContext();
        Assert.Equal(
            new[] { OwnerId, FirstUserId }.Order(),
            (await LoadAsync(check, workspaceId)).Members.Select(m => m.UserId).Order());
    }

    private OctaGridContext NewContext() =>
        new(new DbContextOptionsBuilder<OctaGridContext>().UseOctaGridSqlite(_connection).Options);

    private async Task<Guid> SeedAsync()
    {
        _connection.Open();
        await using var context = NewContext();
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        context.Users.Add(TestData.User(OwnerId, "Owner", "owner@example.com"));
        context.Users.Add(TestData.User(FirstUserId, "First", "first@example.com"));
        context.Users.Add(TestData.User(SecondUserId, "Second", "second@example.com"));
        var workspace = Workspace.Create("Lab", OwnerId, At);
        context.Workspaces.Add(workspace);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        return workspace.Id;
    }

    private async Task<long> VersionAsync(Guid workspaceId)
    {
        await using var context = NewContext();
        return (await context.Workspaces.SingleAsync(w => w.Id == workspaceId, TestContext.Current.CancellationToken)).Version;
    }

    private static Task<Workspace> LoadAsync(OctaGridContext context, Guid workspaceId) =>
        context.Workspaces.Include(w => w.Members).SingleAsync(w => w.Id == workspaceId, TestContext.Current.CancellationToken);
}
