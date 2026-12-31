using OctaGrid.Data.Events;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Data.Models;

/// <summary>
/// The root of the workspace aggregate: the workspace and its members. A change made through these methods also rotates
/// the workspace's <see cref="Entity.Version"/> (see <see cref="OctaGridContext"/>), so two such changes made at the same
/// time cannot both be saved.
/// Printers, places and agents belong to a workspace but are aggregates of their own, referring to it by id.
/// </summary>
public sealed class Workspace : Entity
{
    private readonly List<WorkspaceMember> _members = [];

    // For EF.
    private Workspace()
    {
    }

    public string Name { get; private set; } = string.Empty;

    /// <summary>The members; only those loaded with the workspace (<c>Include</c>) are here.</summary>
    public IReadOnlyCollection<WorkspaceMember> Members => _members;

    /// <summary>Creates a workspace owned by <paramref name="ownerId"/>.</summary>
    public static Workspace Create(string name, Guid ownerId, DateTimeOffset createdAt)
    {
        // The id is set here, not on save, so the member created with it points to it from the start.
        var workspace = new Workspace { Id = Guid.CreateVersion7(), Name = name };
        workspace.AddMember(ownerId, Role.Owner, createdAt);
        return workspace;
    }

    public void Rename(string name)
    {
        if (string.Equals(Name, name, StringComparison.Ordinal))
        {
            return;
        }

        Name = name;
        Raise(new WorkspaceRenamed(Id, name));
    }

    /// <summary>Adds a member. Needs the members loaded.</summary>
    /// <exception cref="ValidationException">The user is already a member.</exception>
    public WorkspaceMember AddMember(Guid userId, Role role, DateTimeOffset joinedAt)
    {
        if (_members.Any(m => m.UserId == userId))
        {
            throw new ValidationException(nameof(userId), "The user is already a member of this workspace.");
        }

        var member = WorkspaceMember.Create(userId, role, joinedAt);
        _members.Add(member);
        return member;
    }
}
