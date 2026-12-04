namespace OctaGrid.Client.Local;

public static class LocalModeFolders
{
    // Separate from the default cache folder, which a standalone agent on this machine prunes.
    public static string FileCache { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OctaGrid.Data",
        "file-cache",
        "local");

    // The user's own files: kept apart from the caches, which uninstall deletes.
    public static string Library { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OctaGrid.Data",
        "library");
}
