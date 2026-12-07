namespace OctaGrid.Client.Local;

/// <summary>Where Local mode keeps its data on this machine; chosen by the host that runs it.</summary>
/// <param name="DatabasePath">The SQLite database file.</param>
/// <param name="ExtensionsFolder">Where users put extensions: <c>&lt;id&gt;/&lt;version&gt;/octagrid-extension.json</c> or a developer's build folder.</param>
/// <param name="ExtensionsStateFile">The file the in-process agent keeps its installed extensions' state in.</param>
public sealed record LocalModeDataPaths(string DatabasePath, string ExtensionsFolder, string ExtensionsStateFile);
