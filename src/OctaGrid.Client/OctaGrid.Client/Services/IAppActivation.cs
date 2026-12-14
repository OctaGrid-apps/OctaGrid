namespace OctaGrid.Client.Services;

/// <summary>Requests, from outside the app, to bring its window back, such as the user starting OctaGrid again.</summary>
public interface IAppActivation
{
    /// <summary>
    /// Raised on any thread when the window should be shown. A request made before anyone listened is raised for the
    /// first listener when it subscribes.
    /// </summary>
    event EventHandler? ShowRequested;
}

/// <summary>Raises show requests, keeping one that comes before the app listens (the app is still starting).</summary>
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
