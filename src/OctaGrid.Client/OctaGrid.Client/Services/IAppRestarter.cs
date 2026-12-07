namespace OctaGrid.Client.Services;

/// <summary>Starts the app again, for settings that take effect only on the next start.</summary>
public interface IAppRestarter
{
    /// <summary>Starts a new instance of the app and shuts this one down.</summary>
    void Restart();
}
