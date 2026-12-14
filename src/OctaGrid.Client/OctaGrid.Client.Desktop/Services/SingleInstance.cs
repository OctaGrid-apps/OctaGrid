using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>
/// Makes sure only one OctaGrid runs per data folder: a second copy would start a second agent on the same database and
/// printers. When OctaGrid is started again, the new process asks the running one to show its window and exits.
/// </summary>
public sealed partial class SingleInstance : IDisposable
{
    // Longer than ClientRuntimeHost.StopTimeout, the most the old process waits for its printer sessions to stop, so a
    // restart does not give up while the old process is still exiting.
    private static readonly TimeSpan RestartWait = TimeSpan.FromSeconds(30);

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private readonly AppActivation _activation = new();
    private RegisteredWaitHandle? _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle show)
    {
        _mutex = mutex;
        _show = show;
        _wait = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => _activation.RequestShow(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>
    /// Show requests from later starts of OctaGrid. One that arrives before the app subscribes is delivered when it
    /// does.
    /// </summary>
    public IAppActivation Activation => _activation;

    /// <summary>
    /// Claims the data folder for this process. When another OctaGrid already holds it, asks that one to show its
    /// window and returns null.
    /// </summary>
    /// <param name="dataFolder">The folder with the database and settings; one OctaGrid may run per folder.</param>
    /// <param name="restarted">
    /// Whether the app restarted itself. The new process then waits for the old one to exit instead of asking it to
    /// show its window.
    /// </param>
    public static SingleInstance? TryStart(string dataFolder, bool restarted)
    {
        var name = InstanceName(dataFolder);
        var mutex = new Mutex(initiallyOwned: false, $@"Local\{name}");
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}-show");
        if (Acquire(mutex, restarted ? RestartWait : TimeSpan.Zero))
        {
            return new SingleInstance(mutex, show);
        }

        // Windows lets only the foreground process bring a window to the front. This process is in the foreground (the
        // user just started it), so it passes that right on to the running OctaGrid.
        _ = AllowSetForegroundWindow(AsfwAny);
        show.Set();
        show.Dispose();
        mutex.Dispose();
        return null;
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _wait = null;
        _show.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }

    public static string InstanceName(string dataFolder)
    {
        var path = Path.GetFullPath(dataFolder).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..16];
        return $"OctaGrid-{hash}";
    }

    private static bool Acquire(Mutex mutex, TimeSpan wait)
    {
        try
        {
            return mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            // The previous OctaGrid crashed while holding the mutex; Windows hands it to this process anyway.
            return true;
        }
    }

    private const int AsfwAny = -1;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
