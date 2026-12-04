using OctaGrid.Client.Desktop.Services;

namespace OctaGrid.Client.Desktop.Tests;

public sealed class UninstallCleanupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "octagrid-tests", Guid.NewGuid().ToString("N"));

    public UninstallCleanupTests() => Directory.CreateDirectory(_root);

    private string Cache => Path.Combine(_root, "file-cache", "local");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static string Write(string folder, string relativePath)
    {
        var path = Path.Combine(folder, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public void The_cache_folder_is_deleted_and_its_neighbours_stay()
    {
        Write(Cache, "index.json");
        Write(Cache, Path.Combine("printer-1", "thumbs", "a.png"));
        var standaloneAgentCache = Write(Path.Combine(_root, "file-cache"), Path.Combine("default", "b.png"));
        var connectorData = Write(Path.Combine(_root, "connectors"), "bambu.json");

        UninstallCleanup.DeleteFolder(Cache);

        Assert.False(Directory.Exists(Cache));
        Assert.True(File.Exists(standaloneAgentCache));
        Assert.True(File.Exists(connectorData));
    }

    [Fact]
    public void A_missing_folder_is_not_an_error()
    {
        UninstallCleanup.DeleteFolder(Cache);

        Assert.False(Directory.Exists(Cache));
    }

    [Fact]
    public void A_locked_file_is_skipped_and_the_rest_is_deleted()
    {
        var locked = Write(Cache, Path.Combine("printer-1", "locked.png"));
        var other = Write(Cache, Path.Combine("printer-2", "other.png"));

        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            UninstallCleanup.DeleteFolder(Cache);
        }

        Assert.True(File.Exists(locked));
        Assert.False(File.Exists(other));
        Assert.False(Directory.Exists(Path.GetDirectoryName(other)));
    }
}
