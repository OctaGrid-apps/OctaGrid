using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using OctaGrid.Client.Services;
using Velopack.Locators;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>
/// Launch at startup for the Setup.exe (Velopack) install: a value under the current user's Run registry key. It points
/// into Velopack's "current" folder, whose path stays the same across updates, so an update does not need to rewrite
/// it.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RunKeyStartupLaunch : IStartupLaunch
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    // Where Task Manager and Settings > Apps > Startup record that the user turned a Run entry off.
    private const string StartupApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public const string ValueName = "OctaGrid";

    private readonly ILogger<RunKeyStartupLaunch> _logger;

    public RunKeyStartupLaunch(ILogger<RunKeyStartupLaunch>? logger = null)
    {
        _logger = logger ?? NullLogger<RunKeyStartupLaunch>.Instance;
    }

    /// <summary>
    /// True only for an install made by Setup.exe. A development build or a portable copy has no fixed path to start.
    /// </summary>
    public bool IsSupported => ExecutablePath is not null;

    private static string? ExecutablePath
    {
        get
        {
            if (!VelopackLocator.IsCurrentSet
                || VelopackLocator.Current is not { CurrentlyInstalledVersion: not null, IsPortable: false, AppContentDir: { } contentDir, ThisExeRelativePath: { } exe })
            {
                return null;
            }

            return Path.Combine(contentDir, exe);
        }
    }

    public Task<StartupLaunchState> ApplyAsync(bool enabled, CancellationToken cancellationToken)
    {
        if (ExecutablePath is not { } path)
        {
            return Task.FromResult(StartupLaunchState.Unsupported);
        }

        using var run = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (!enabled)
        {
            if (run.GetValue(ValueName) is not null)
            {
                run.DeleteValue(ValueName, throwOnMissingValue: false);
                _logger.LogInformation("Removed the sign-in start entry");
            }

            return Task.FromResult(StartupLaunchState.Disabled);
        }

        var command = $"\"{path}\" {StartupArguments.Background}";
        if (!string.Equals(run.GetValue(ValueName) as string, command, StringComparison.Ordinal))
        {
            run.SetValue(ValueName, command);
            _logger.LogInformation("Wrote the sign-in start entry for {Path}", path);
        }

        using var approved = Registry.CurrentUser.OpenSubKey(StartupApprovedPath);
        return Task.FromResult(IsTurnedOffByUser(approved?.GetValue(ValueName) as byte[])
            ? StartupLaunchState.DisabledByUser
            : StartupLaunchState.Enabled);
    }

    /// <summary>
    /// Reads the value Task Manager and Windows Settings keep for a startup entry. Its format is undocumented: the
    /// first byte is 0x02 when the user turned the entry on and 0x03 when they turned it off, and the rest holds the
    /// time of the change. No value means the user never changed it.
    /// </summary>
    public static bool IsTurnedOffByUser(byte[]? approved) => approved is { Length: > 0 } && (approved[0] & 1) == 1;

    /// <summary>
    /// Removes the entry when the app is uninstalled. Errors are ignored, so they cannot fail the uninstall.
    /// </summary>
    public static void Remove()
    {
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            run?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
        }
    }
}
