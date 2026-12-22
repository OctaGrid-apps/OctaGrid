using System.Runtime.Versioning;
using Microsoft.Win32;
using Velopack.Locators;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>
/// The entry Setup.exe (Velopack) adds to Settings > Apps > Installed apps. Velopack writes it with the numeric version
/// only, on install and again on every update, so the pre-release label is written back here.
/// </summary>
[SupportedOSPlatform("windows")]
public static class InstalledAppEntry
{
    private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>
    /// Does nothing unless the app was installed by Setup.exe. Errors are ignored, so they cannot stop the app or an
    /// update.
    /// </summary>
    public static void ShowFullVersion()
    {
        if (!VelopackLocator.IsCurrentSet
            || VelopackLocator.Current is not { CurrentlyInstalledVersion: { } version, IsPortable: false, AppId: { } appId })
        {
            return;
        }

        try
        {
            using var uninstall = Registry.CurrentUser.OpenSubKey(UninstallKeyPath);
            if (uninstall is not null)
            {
                SetDisplayVersion(uninstall, appId, version.ToFullString());
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
        }
    }

    public static void SetDisplayVersion(RegistryKey uninstallKey, string appId, string version)
    {
        using var entry = uninstallKey.OpenSubKey(appId, writable: true);
        entry?.SetValue("DisplayVersion", version);
    }
}
