namespace OctaGrid.Client.Services;

/// <summary>
/// Requests from outside the app to show its window, such as the user starting OctaGrid while it already runs.
/// </summary>
public interface IAppActivation
{
    /// <summary>
    /// Raised, on any thread, when the window should be shown. A request made before anything subscribed is raised for
    /// the first subscriber as soon as it subscribes.
    /// </summary>
    event EventHandler? ShowRequested;
}

/// <summary>
/// Delivers show requests. One that arrives while the app is still starting, before it subscribes, is kept and
/// delivered when it does.
/// </summary>
public sealed class AppActivation : IAppActivation
{
    private readonly Lock _lock = new();
    private EventHandler? _showRequested;
    private bool _pending;

    public event EventHandler? ShowRequested
    {
        add
        {
            bool replay;
            lock (_lock)
            {
                _showRequested += value;
                replay = _pending;
                _pending = false;
            }

            if (replay)
            {
                value?.Invoke(this, EventArgs.Empty);
            }
        }
        remove
        {
            lock (_lock)
            {
                _showRequested -= value;
            }
        }
    }

    /// <summary>Asks for the window to be shown. Safe from any thread.</summary>
    public void RequestShow()
    {
        EventHandler? handlers;
        lock (_lock)
        {
            handlers = _showRequested;
            _pending = handlers is null;
        }

        handlers?.Invoke(this, EventArgs.Empty);
    }
}
