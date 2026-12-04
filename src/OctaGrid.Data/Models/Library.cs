using OctaGrid.Data.Events;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Data.Models;

/// <summary>
/// The root of a workspace's folder tree, one per workspace. The rules that span the tree are kept here, and a change
/// made through these methods rotates the library's <see cref="Entity.Version"/> (see <see cref="OctaGridContext"/>),
/// so two moves made at the same time cannot both be saved and form a cycle. Every method needs the folders loaded.
/// </summary>
public sealed class Library : Entity
{
    /// <summary>How many folders may be nested below the root.</summary>
    public const int MaxDepth = 8;

    private readonly List<LibraryFolder> _folders = [];

    // For EF.
    private Library()
    {
    }

    public Guid WorkspaceId { get; private set; }

    /// <summary>The folders; only those loaded with the library (<c>Include</c>) are here.</summary>
    public IReadOnlyCollection<LibraryFolder> Folders => _folders;

    public LibraryFolder Root => _folders.Single(f => f.IsRoot);

    /// <summary>Creates a library with its root folder.</summary>
    public static Library Create(Guid workspaceId)
    {
        var library = new Library { Id = Guid.CreateVersion7(), WorkspaceId = workspaceId };
        library._folders.Add(LibraryFolder.Create(library.Id, parentId: null, name: string.Empty));
        return library;
    }

    /// <exception cref="NotFoundException">The folder is not one of this library's.</exception>
    public LibraryFolder Folder(Guid folderId) =>
        _folders.FirstOrDefault(f => f.Id == folderId) ?? throw new NotFoundException(nameof(LibraryFolder), folderId);

    /// <exception cref="ValidationException">The name is taken, or the tree would be too deep.</exception>
    public LibraryFolder AddFolder(Guid parentId, string name)
    {
        var parent = Folder(parentId);
        EnsureNameIsFree(parent.Id, name, except: null);
        EnsureDepth(DepthOf(parent) + 1);

        var folder = LibraryFolder.Create(Id, parent.Id, name);
        _folders.Add(folder);
        RaiseChanged();
        return folder;
    }

    /// <exception cref="ValidationException">It is the root folder, or the name is taken.</exception>
    public void RenameFolder(Guid folderId, string name)
    {
        var folder = ChangeableFolder(folderId);
        if (string.Equals(folder.Name, name, StringComparison.Ordinal))
        {
            return;
        }

        EnsureNameIsFree(folder.ParentId!.Value, name, except: folder);
        folder.SetName(name);
        RaiseChanged();
    }

    /// <exception cref="ValidationException">
    /// It is the root folder, the destination is inside it, the name is taken there, or the tree would be too deep.
    /// </exception>
    public void MoveFolder(Guid folderId, Guid parentId)
    {
        var folder = ChangeableFolder(folderId);
        var parent = Folder(parentId);
        if (folder.ParentId == parent.Id)
        {
            return;
        }

        var subtree = Subtree(folder);
        if (subtree.Contains(parent))
        {
            throw new ValidationException(nameof(parentId), "A folder cannot be moved into itself.");
        }

        EnsureNameIsFree(parent.Id, folder.Name, except: folder);
        var height = subtree.Max(DepthOf) - DepthOf(folder);
        EnsureDepth(DepthOf(parent) + 1 + height);

        folder.ParentId = parent.Id;
        RaiseChanged();
    }

    /// <summary>Removes a folder and the folders inside it. The caller removes the files they hold.</summary>
    /// <returns>The removed folders.</returns>
    /// <exception cref="ValidationException">It is the root folder.</exception>
    public IReadOnlyList<LibraryFolder> RemoveFolder(Guid folderId)
    {
        var removed = Subtree(ChangeableFolder(folderId));
        foreach (var folder in removed)
        {
            _folders.Remove(folder);
        }

        RaiseChanged();
        return removed;
    }

    /// <summary>A folder and every folder inside it.</summary>
    public IReadOnlyList<LibraryFolder> Subtree(LibraryFolder folder)
    {
        var result = new List<LibraryFolder> { folder };
        for (var i = 0; i < result.Count; i++)
        {
            result.AddRange(_folders.Where(f => f.ParentId == result[i].Id));
        }

        return result;
    }

    private LibraryFolder ChangeableFolder(Guid folderId)
    {
        var folder = Folder(folderId);
        return folder.IsRoot
            ? throw new ValidationException(nameof(folderId), "The library's top folder cannot be changed.")
            : folder;
    }

    // The root is at depth 0.
    private int DepthOf(LibraryFolder folder)
    {
        var depth = 0;
        for (var current = folder; current.ParentId is { } parentId; current = Folder(parentId))
        {
            depth++;
        }

        return depth;
    }

    private static void EnsureDepth(int depth)
    {
        if (depth > MaxDepth)
        {
            throw new ValidationException("name", $"Folders can be nested at most {MaxDepth} deep.");
        }
    }

    private void EnsureNameIsFree(Guid parentId, string name, LibraryFolder? except)
    {
        var normalized = LibraryFile.Normalize(name);
        if (_folders.Any(f => f != except && f.ParentId == parentId && f.NormalizedName == normalized))
        {
            throw new ValidationException("name", $"There is already a folder named '{name}' here.");
        }
    }

    private void RaiseChanged() => Raise(new LibraryFoldersChanged(Id, WorkspaceId));
}
