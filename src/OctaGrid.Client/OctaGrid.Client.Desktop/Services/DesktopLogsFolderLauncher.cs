using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.Desktop.Services;

internal sealed class DesktopLogsFolderLauncher : ILogsFolderLauncher
{
    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        var folderPath = DesktopDataPaths.LogsFolder;
        if (!Directory.Exists(folderPath))
        {
            return;
        }

        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            && TopLevel.GetTopLevel(desktop.MainWindow)?.Launcher is { } launcher)
        {
            await launcher.LaunchUriAsync(new Uri(folderPath));
        }
    }
}
