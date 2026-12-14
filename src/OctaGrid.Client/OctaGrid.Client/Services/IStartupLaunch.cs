namespace OctaGrid.Client.Services;

/// <summary>Whether the operating system starts the app when the user signs in.</summary>
public interface IStartupLaunch
{
    /// <summary>Whether this install can be started at sign-in. A development build or a portable copy cannot.</summary>
    bool IsSupported { get; }

    /// <summary>
    /// Asks the operating system to start the app at sign-in, or not to. The user's and the administrator's own choice
    /// (Windows Settings, Task Manager, group policy) is never overridden.
    /// </summary>
    /// <returns>What the operating system will do after the request.</returns>
    Task<StartupLaunchState> ApplyAsync(bool enabled, CancellationToken cancellationToken);
}

/// <summary>What the operating system does at sign-in.</summary>
public enum StartupLaunchState
{
    /// <summary>The app is not started at sign-in.</summary>
    Disabled,

    /// <summary>The app is started at sign-in.</summary>
    Enabled,

    /// <summary>The user turned it off in the operating system; only they can turn it on again there.</summary>
    DisabledByUser,

    /// <summary>An administrator's policy keeps it off.</summary>
    DisabledByPolicy,

    /// <summary>An administrator's policy keeps it on.</summary>
    EnabledByPolicy,

    /// <summary>This install cannot be started at sign-in.</summary>
    Unsupported
}

/// <summary>For hosts that cannot start the app at sign-in.</summary>
public sealed class NullStartupLaunch : IStartupLaunch
{
    public bool IsSupported => false;

    public Task<StartupLaunchState> ApplyAsync(bool enabled, CancellationToken cancellationToken) =>
        Task.FromResult(StartupLaunchState.Unsupported);
}

/// <summary>Command-line arguments the app is started with by Windows or by itself.</summary>
public static class StartupArguments
{
    /// <summary>Started at sign-in: the app opens in the tray instead of showing its window.</summary>
    public const string Background = "--background";

    /// <summary>Started by the app restarting itself: wait for the old process to end rather than hand over to it.</summary>
    public const string Restarted = "--restarted";

    public static bool IsBackground(IReadOnlyList<string>? args) => Has(args, Background);

    public static bool IsRestarted(IReadOnlyList<string>? args) => Has(args, Restarted);

    private static bool Has(IReadOnlyList<string>? args, string argument) =>
        args?.Any(a => string.Equals(a, argument, StringComparison.OrdinalIgnoreCase)) == true;
}
