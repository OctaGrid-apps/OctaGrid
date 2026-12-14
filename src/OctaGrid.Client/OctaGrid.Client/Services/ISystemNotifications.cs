namespace OctaGrid.Client.Services;

/// <summary>Notifications shown by the operating system, which reach the user while the app's window is hidden.</summary>
public interface ISystemNotifications
{
    /// <summary>Raised on any thread when the user clicks a notification.</summary>
    event EventHandler? Activated;

    /// <summary>Shows a notification. Never throws: a notification that cannot be shown is logged and dropped.</summary>
    void Show(string title, string message);
}

/// <summary>For hosts without operating-system notifications.</summary>
public sealed class NullSystemNotifications : ISystemNotifications
{
    public event EventHandler? Activated
    {
        add { }
        remove { }
    }

    public void Show(string title, string message)
    {
    }
}
