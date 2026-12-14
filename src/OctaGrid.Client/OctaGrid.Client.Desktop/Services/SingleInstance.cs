using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>
/// One OctaGrid per data folder: a second one would start a second agent on the same database and printers. Starting
/// the app again brings the running one's window back instead.
/// </summary>
public sealed partial class SingleInstance : IDisposable
{
    // Longer than ClientRuntimeHost.StopTimeout, so a restarting app has stopped its agent before giving up.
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

    /// <summary>Show requests from later starts, kept until the app listens.</summary>
    public IAppActivation Activation => _activation;

    /// <summary>
    /// Becomes the app's only instance, or, when another one runs, asks it to show its window and returns null. A
    /// restarted app waits for the instance it replaces to end first.
    /// </summary>
    public static SingleInstance? TryStart(string dataFolder, bool restarted)
    {
        var name = InstanceName(dataFolder);
        var mutex = new Mutex(initiallyOwned: false, $@"Local\{name}");
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}-show");
        if (Acquire(mutex, restarted ? RestartWait : TimeSpan.Zero))
        {
            return new SingleInstance(mutex, show);
        }

        // The running instance is in the background, so Windows would not let it bring its window to the front.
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
            // The previous instance ended without releasing it (a crash); it is ours now.
            return true;
        }
    }

    private const int AsfwAny = -1;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
