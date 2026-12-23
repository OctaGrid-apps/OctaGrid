namespace OctaGrid.Agent.Core;

/// <summary>Where an agent keeps machine-local data that does not roam with the user.</summary>
public static class AgentLocalData
{
    /// <summary>
    /// <c>%LocalAppData%/OctaGrid.Data</c>. Not <c>%LocalAppData%/OctaGrid</c>, which the installer
    /// replaces on update and deletes on uninstall. Not roaming: the data is machine-specific, can be large
    /// and is rebuilt when lost.
    /// </summary>
    /// <remarks>
    /// Unverified, because on Unix the verified lookup returns an empty path while the user's data folder does not
    /// exist, which would put the data in the current directory.
    /// </remarks>
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "OctaGrid.Data");

    /// <summary>
    /// Where the agent keeps files it needs only for a while. Not the system's temporary folder, which every
    /// account on the computer shares on Unix.
    /// </summary>
    public static string Temporary { get; } = Path.Combine(Root, "temp");
}
