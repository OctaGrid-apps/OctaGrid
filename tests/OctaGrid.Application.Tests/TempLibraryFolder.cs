using OctaGrid.Application.Library;
using OctaGrid.Application.Services;
using OctaGrid.Data;

namespace OctaGrid.Application.Tests;

/// <summary>A library store in a folder of its own, deleted afterwards.</summary>
internal sealed class TempLibraryFolder : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("octagrid-library-");

    public TempLibraryFolder()
    {
        Store = new FolderLibraryFileStore(_folder.FullName);
    }

    public FolderLibraryFileStore Store { get; }

    /// <summary>Everything stored or left in staging.</summary>
    public IReadOnlyList<string> Files() => Directory.GetFiles(_folder.FullName, "*", SearchOption.AllDirectories);

    public LibraryService Service(OctaGridContext context, ILibraryFileStore? store = null, ILibraryLimits? limits = null) =>
        new(context, TestAccess.For(context), store ?? Store, limits ?? new DefaultLibraryLimits());

    public void Dispose() => _folder.Delete(recursive: true);
}
