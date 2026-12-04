namespace OctaGrid.Data.Models;

/// <summary>A folder of a <see cref="Library"/>, changed only through it.</summary>
public sealed class LibraryFolder : Entity
{
    // For EF.
    private LibraryFolder()
    {
    }

    public Guid LibraryId { get; private set; }

    /// <summary>Null only for the root folder.</summary>
    public Guid? ParentId { get; internal set; }

    /// <summary>Empty for the root folder.</summary>
    public string Name { get; private set; } = string.Empty;

    public string NormalizedName { get; private set; } = string.Empty;

    public bool IsRoot => ParentId is null;

    internal static LibraryFolder Create(Guid libraryId, Guid? parentId, string name)
    {
        var folder = new LibraryFolder { Id = Guid.CreateVersion7(), LibraryId = libraryId, ParentId = parentId };
        folder.SetName(name);
        return folder;
    }

    internal void SetName(string name)
    {
        Name = name;
        NormalizedName = LibraryFile.Normalize(name);
    }
}
