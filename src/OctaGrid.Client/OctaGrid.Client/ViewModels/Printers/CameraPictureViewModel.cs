using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Contracts;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.ViewModels;

/// <summary>The live picture of one printer's camera, for the card and for the camera window. Used on the UI thread.</summary>
public partial class CameraPictureViewModel : ViewModelBase
{
    /// <summary>The delay before the camera is retried after a failure.</summary>
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private readonly IPrinterCommandsClient _commands;
    private readonly ILogger _logger;
    private readonly Guid _printerId;
    private readonly TimeProvider _time;
    private CancellationTokenSource? _stop;

    public CameraPictureViewModel(Guid printerId, IPrinterCommandsClient commands, ILogger logger, TimeProvider? time = null)
    {
        _printerId = printerId;
        _commands = commands;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Whether the camera is connected. Setting it to false clears the picture.</summary>
    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    /// <summary>The newest picture as a JPEG, or null while there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    public partial byte[]? Frame { get; private set; }

    /// <summary>The orientation of the picture.</summary>
    [ObservableProperty]
    public partial PrinterCamera? Camera { get; private set; }

    /// <summary>The reason there is no picture, or null. The camera is retried after <see cref="RetryDelay"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    public partial string? ErrorMessage { get; private set; }

    public bool IsLoading => Frame is null && ErrorMessage is null;

    partial void OnIsRunningChanged(bool value)
    {
        _stop?.Cancel();
        _stop?.Dispose();
        _stop = null;
        Frame = null;
        ErrorMessage = null;
        if (value)
        {
            _stop = new CancellationTokenSource();
            _ = RunAsync(_stop.Token);
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            string error;
            try
            {
                await ShowPicturesAsync(cancellationToken);
                error = "The camera sends no pictures.";
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (AppException ex)
            {
                error = ex.Message;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Showing the camera of printer {PrinterId} failed", _printerId);
                error = "The camera cannot be shown.";
            }

            // A stale picture must not be mistaken for a live one.
            Frame = null;
            ErrorMessage = error;
            await Task.Delay(RetryDelay, _time, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    private async Task ShowPicturesAsync(CancellationToken cancellationToken)
    {
        var camera = await _commands.GetCameraAsync(_printerId, cancellationToken)
            ?? throw new NotFoundException("This printer has no camera OctaGrid can show.");
        cancellationToken.ThrowIfCancellationRequested();
        Camera = camera;
        await foreach (var frame in _commands.WatchCameraAsync(_printerId, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Frame = frame;
            ErrorMessage = null;
        }
    }
}
