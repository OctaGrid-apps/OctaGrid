namespace OctaGrid.Client.Contracts;

/// <summary>
/// What a client mode has to finish before the UI may call the backend. Local mode applies the database migrations and
/// provisions the local user, workspace and agent. The UI shows a loading state while it runs and an error, with a way
/// to try again, when it fails.
/// </summary>
public interface IClientStartup
{
    /// <summary>Gets the mode ready. Safe to call again after it failed.</summary>
    Task PrepareAsync(CancellationToken cancellationToken);
}
