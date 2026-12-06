namespace OctaGrid.Extensions.Models;

/// <summary>
/// Plain-data description of a connector. It travels from the Agent to every client (including a
/// browser client) so the UI can list connectors, build the add-printer form and show commands
/// without any connector code running on the client.
/// </summary>
/// <param name="Id">Stable extension id in the form <c>publisher.name</c> (see <see cref="ExtensionId"/>).</param>
/// <param name="DisplayName">Name shown to users.</param>
/// <param name="Version">Version of the connector itself (SemVer).</param>
/// <param name="Publisher">Publisher shown to users.</param>
/// <param name="Capabilities">Optional features the connector supports.</param>
/// <param name="Settings">Settings the user provides for each printer.</param>
/// <param name="CustomCommands">Commands for Expert mode.</param>
/// <param name="IconUri">Optional icon (data URI or HTTPS URL).</param>
public sealed record ConnectorDescriptor(
    string Id,
    string DisplayName,
    string Version,
    string Publisher,
    ConnectorCapabilities Capabilities,
    IReadOnlyList<SettingField> Settings,
    IReadOnlyList<CustomCommandDescriptor> CustomCommands,
    string? IconUri = null)
{
    /// <summary>
    /// File name endings the printer accepts as an upload, such as <c>.gcode</c> or <c>.gcode.3mf</c>, compared without
    /// regard to case. Empty when the printer accepts none, which is also what a connector that does not set it
    /// declares: the app offers it no files from the library.
    /// </summary>
    public IReadOnlyList<string> UploadExtensions { get; init; } = [];

    /// <summary>Whether the printer accepts a file with this name as an upload.</summary>
    /// <param name="fileName">The name of the file, including its extension.</param>
    public bool AcceptsUpload(string fileName) =>
        UploadExtensions.Any(extension => extension.Length > 0 && fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
}
