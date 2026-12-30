using Avalonia.Controls;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;

namespace OctaGrid.Client.Services;

/// <summary>Camera windows on a desktop: real windows, for every platform that has them.</summary>
public sealed class CameraWindows : ICameraWindows
{
    private readonly IPrinterCommandsClient _commands;
    private readonly ILogger<CameraPictureViewModel> _logger;
    private readonly Dictionary<Guid, Window> _windows = [];

    public CameraWindows(IPrinterCommandsClient commands, ILogger<CameraPictureViewModel> logger)
    {
        _commands = commands;
        _logger = logger;
    }

    public event EventHandler? Changed;

    public bool IsAnyOpen => _windows.Count > 0;

    public bool IsOpen(Guid printerId) => _windows.ContainsKey(printerId);

    public void Open(Guid printerId, string printerName)
    {
        if (_windows.TryGetValue(printerId, out var open))
        {
            if (open.WindowState == WindowState.Minimized)
            {
                open.WindowState = WindowState.Normal;
            }

            open.Activate();
            return;
        }

        var picture = new CameraPictureViewModel(printerId, _commands, _logger);
        var window = new CameraWindow { Title = $"{printerName} – Camera", DataContext = picture };
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty)
            {
                picture.IsRunning = window.WindowState != WindowState.Minimized;
            }
        };
        window.Closed += (_, _) =>
        {
            picture.IsRunning = false;
            _windows.Remove(printerId);
            Changed?.Invoke(this, EventArgs.Empty);
        };

        // No owner: the window stays when the main window is hidden in the tray.
        window.Show();
        _windows[printerId] = window;
        picture.IsRunning = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Close(Guid printerId)
    {
        if (_windows.TryGetValue(printerId, out var window))
        {
            window.Close();
        }
    }
}
