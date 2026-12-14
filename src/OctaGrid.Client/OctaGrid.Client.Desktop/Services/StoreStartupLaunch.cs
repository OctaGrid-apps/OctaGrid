using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Services;
using Windows.ApplicationModel;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>
/// Launch at startup for the Microsoft Store (MSIX) install: the startup task declared in Package.appxmanifest.
/// </summary>
public sealed class StoreStartupLaunch : IStartupLaunch
{
    /// <summary>The TaskId in Package.appxmanifest.</summary>
    public const string TaskId = "OctaGridStartup";

    private readonly ILogger<StoreStartupLaunch> _logger;

    public StoreStartupLaunch(ILogger<StoreStartupLaunch>? logger = null)
    {
        _logger = logger ?? NullLogger<StoreStartupLaunch>.Instance;
    }

    public bool IsSupported => true;

    public async Task<StartupLaunchState> ApplyAsync(bool enabled, CancellationToken cancellationToken)
    {
        var task = await StartupTask.GetAsync(TaskId).AsTask(cancellationToken);
        var state = task.State;
        if (enabled && state == StartupTaskState.Disabled)
        {
            // For a packaged desktop app Windows enables the task without asking the user. A task the user turned off
            // in Windows stays off: RequestEnableAsync then returns DisabledByUser.
            state = await task.RequestEnableAsync().AsTask(cancellationToken);
            _logger.LogInformation("Startup task enable requested: {State}", state);
        }
        else if (!enabled && state == StartupTaskState.Enabled)
        {
            task.Disable();
            state = task.State;
            _logger.LogInformation("Startup task disabled");
        }

        return state switch
        {
            StartupTaskState.Enabled => StartupLaunchState.Enabled,
            StartupTaskState.DisabledByUser => StartupLaunchState.DisabledByUser,
            StartupTaskState.DisabledByPolicy => StartupLaunchState.DisabledByPolicy,
            StartupTaskState.EnabledByPolicy => StartupLaunchState.EnabledByPolicy,
            _ => StartupLaunchState.Disabled
        };
    }

    /// <summary>Whether Windows started this process for the startup task, at sign-in.</summary>
    public static bool WasStartedAtSignIn()
    {
        try
        {
            return AppInstance.GetActivatedEventArgs()?.Kind == Windows.ApplicationModel.Activation.ActivationKind.StartupTask;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }
}
