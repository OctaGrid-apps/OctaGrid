using OctaGrid.Client.Local;

namespace OctaGrid.Client.Desktop;

/// <summary>The Desktop app's data folder under the user's roaming app data, and the files it keeps there.</summary>
internal static class DesktopDataPaths
{
    private static readonly Lazy<string> LazyDataFolder = new(InitializeDataFolder);

    public static string DataFolder => LazyDataFolder.Value;

    public static string LogsFolder => Path.Combine(DataFolder, "logs");

    public static string SettingsPath => Path.Combine(DataFolder, "octaGrid.config.json");

    // The user's files until the user decides where they go: not under a cache folder, which uninstall deletes.
    public static string SlicerInbox => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OctaGrid.Data",
        "slicer-inbox");

    public static LocalModeDataPaths LocalMode() => new(
        DatabasePath: Path.Combine(DataFolder, "octagrid.db"),
        ExtensionsFolder: Path.Combine(DataFolder, "extensions"),
        ExtensionsStateFile: Path.Combine(DataFolder, "extensions.json"));

    private static string InitializeDataFolder()
    {
        var targetDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
            "OctaGrid");

        Directory.CreateDirectory(targetDir);
        return targetDir;
    }
}
