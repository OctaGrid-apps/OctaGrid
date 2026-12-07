namespace OctaGrid.Client.Services;

/// <summary>Shows the app's log files to the user; implemented by each host, which knows where it writes them.</summary>
public interface ILogsFolderLauncher
{
    /// <summary>Opens the folder the logs are written to in the platform's file browser; does nothing when it does not exist yet.</summary>
    Task OpenAsync(CancellationToken cancellationToken);
}
