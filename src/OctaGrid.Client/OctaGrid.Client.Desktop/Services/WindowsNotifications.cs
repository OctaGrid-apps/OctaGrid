using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using OctaGrid.Client.Services;
using Velopack.Locators;
using Windows.UI.Notifications;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>
/// Windows notifications (toasts). Windows shows the app's name on each one, taken from the app's identity. The MSIX
/// package has its own. Other builds register an AppUserModelId for the current user with the display name OctaGrid:
/// the Setup.exe install uses the id of its Start menu shortcut, and other builds use OctaGrid.Desktop.
/// </summary>
[SupportedOSPlatform("windows10.0.17763.0")]
public sealed class WindowsNotifications : ISystemNotifications
{
    private const string AppIdsKey = @"Software\Classes\AppUserModelId";
    private const string DevelopmentAppId = "OctaGrid.Desktop";

    private readonly ILogger<WindowsNotifications> _logger;
    private readonly ToastNotifier? _notifier;

    public WindowsNotifications(ILogger<WindowsNotifications>? logger = null)
    {
        _logger = logger ?? NullLogger<WindowsNotifications>.Instance;
        try
        {
            _notifier = PackageEnvironment.IsRunningAsPackaged()
                ? ToastNotificationManager.CreateToastNotifier()
                : ToastNotificationManager.CreateToastNotifier(RegisterAppId());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Windows notifications are not available; printer alerts will not be shown");
        }
    }

    public event EventHandler? Activated;

    public void Show(string title, string message)
    {
        if (_notifier is null)
        {
            return;
        }

        try
        {
            var content = ToastNotificationManager.GetTemplateContent(ToastTemplateType.ToastText02);
            var lines = content.GetElementsByTagName("text");
            lines[0].AppendChild(content.CreateTextNode(title));
            lines[1].AppendChild(content.CreateTextNode(message));

            var toast = new ToastNotification(content);
            toast.Activated += (_, _) => Activated?.Invoke(this, EventArgs.Empty);
            _notifier.Show(toast);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not show a Windows notification");
        }
    }

    /// <summary>
    /// Removes the registration when the app is uninstalled. Errors are ignored, so they cannot fail the uninstall.
    /// </summary>
    public static void Unregister()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree($@"{AppIdsKey}\{AppId}", throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
        }
    }

    private static string AppId =>
        VelopackLocator.IsCurrentSet && VelopackLocator.Current is { CurrentlyInstalledVersion: not null, AppUserModelId: { Length: > 0 } id }
            ? id
            : DevelopmentAppId;

    private static string RegisterAppId()
    {
        var appId = AppId;
        using var key = Registry.CurrentUser.CreateSubKey($@"{AppIdsKey}\{appId}");
        key.SetValue("DisplayName", "OctaGrid");
        return appId;
    }
}
