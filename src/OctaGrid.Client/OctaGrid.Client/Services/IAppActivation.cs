namespace OctaGrid.Client.Services;

/// <summary>Requests, from outside the app, to bring its window back, such as the user starting OctaGrid again.</summary>
public interface IAppActivation
{
    /// <summary>Raised on any thread when the window should be shown.</summary>
    event EventHandler? ShowRequested;
}
