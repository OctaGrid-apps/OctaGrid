namespace OctaGrid.Client.Desktop.Services;

public static class UninstallCleanup
{
    // Best effort: an uninstall must not fail over a cache, so whatever cannot be deleted is left behind.
    public static void DeleteFolder(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return;
            }

            foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            {
                TryDelete(() => File.Delete(file));
            }

            // Deepest first, so each folder is empty when its turn comes.
            foreach (var directory in Directory.GetDirectories(folder, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                TryDelete(() => Directory.Delete(directory));
            }

            TryDelete(() => Directory.Delete(folder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
