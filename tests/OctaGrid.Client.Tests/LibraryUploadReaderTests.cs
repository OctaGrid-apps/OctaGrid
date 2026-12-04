using OctaGrid.Client.Services;

namespace OctaGrid.Client.Tests;

/// <summary>What of a picked or dropped selection is added to the library.</summary>
public class LibraryUploadReaderTests
{
    private static LibraryUploadReader.Entry File(string name) => new(name, () => Task.FromResult<Stream>(new MemoryStream()), null);

    private static LibraryUploadReader.Entry Folder(string name, params LibraryUploadReader.Entry[] children) =>
        new(name, null, () => Of(children));

    private static async IAsyncEnumerable<LibraryUploadReader.Entry> Of(IEnumerable<LibraryUploadReader.Entry> entries)
    {
        foreach (var entry in entries)
        {
            await Task.Yield();
            yield return entry;
        }
    }

    [Fact]
    public async Task A_folder_keeps_its_structure_and_leaves_other_files_out()
    {
        var request = await LibraryUploadReader.ReadAsync(
            [File("chosen.stl"), Folder("Parts", File("a.GCODE"), File("readme.txt"), Folder("Small", File("b.3mf")))],
            folderId: null);

        // The file chosen by itself stays, so the library can say why it refuses it.
        Assert.Equal(["chosen.stl", "a.GCODE", "b.3mf"], request.Files.Select(f => f.Name));
        Assert.Equal(["Parts", "Small"], request.Files[2].Folders);
        Assert.Equal(1, request.Skipped);
        Assert.False(request.Truncated);
    }

    [Fact]
    public async Task More_files_than_are_added_at_once_are_cut_off()
    {
        var files = Enumerable.Range(0, LibraryUploadReader.MaxFiles + 1).Select(i => File($"{i}.gcode")).ToArray();

        var request = await LibraryUploadReader.ReadAsync(files, folderId: null);

        Assert.Equal(LibraryUploadReader.MaxFiles, request.Files.Count);
        Assert.True(request.Truncated);
    }

    [Fact]
    public async Task Folders_nested_deeper_than_the_library_allows_are_not_walked()
    {
        var folder = Folder("deepest", File("a.gcode"));
        for (var i = 0; i < 9; i++)
        {
            folder = Folder($"{i}", folder);
        }

        var request = await LibraryUploadReader.ReadAsync([folder], folderId: null);

        Assert.Empty(request.Files);
        Assert.True(request.Truncated);
    }
}
