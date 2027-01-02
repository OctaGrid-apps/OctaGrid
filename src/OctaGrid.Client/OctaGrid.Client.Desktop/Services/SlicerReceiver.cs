using System.Net;
using System.Security.Cryptography;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Secrets;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>Runs the slicer listener while the settings ask for it, and starts it again when the port or the key changes.</summary>
internal sealed class SlicerReceiver : ISlicerReceiver, IClientRuntime
{
    private const string KeyPurpose = "slicer-api-key";
    private const int AccessDenied = 5;

    private readonly SlicerInbox _inbox;
    private readonly ILogger<SlicerReceiver> _logger;
    private readonly ISecretProtector _protector;
    private readonly IAppSettingsStore _settings;

    // Holds one signal: however many changes come, the settings are read once more after the last.
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private volatile SlicerReceiverStatus _status = SlicerReceiverStatus.Off;

    public SlicerReceiver(SlicerInbox inbox, IAppSettingsStore settings, ISecretProtector protector, ILogger<SlicerReceiver>? logger = null)
    {
        _inbox = inbox;
        _settings = settings;
        _protector = protector;
        _logger = logger ?? NullLogger<SlicerReceiver>.Instance;
    }

    public event EventHandler? StatusChanged;

    public SlicerReceiverStatus Status => _status;

    public Task RenewApiKeyAsync(CancellationToken cancellationToken)
    {
        var key = _protector.Protect(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)), KeyPurpose);
        return _settings.UpdateAsync(s => s with { ProtectedSlicerApiKey = key }, cancellationToken);
    }

    // Started on the UI thread; reading the inbox takes the disk. The settings are still changed on the UI thread, where
    // the app's own handlers of their changes expect to run.
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var settingsThread = SynchronizationContext.Current is null ? TaskScheduler.Default : TaskScheduler.FromCurrentSynchronizationContext();
        return Task.Run(() => RunAsync(settingsThread, cancellationToken), cancellationToken);
    }

    private async Task RunAsync(TaskScheduler settingsThread, CancellationToken cancellationToken)
    {
        SlicerListener? listener = null;
        (bool, int, string?)? applied = null;
        _settings.SettingsChanged += OnSettingsChanged;
        _settings.ChangeTakenBack += OnSettingsChanged;
        try
        {
            try
            {
                await _inbox.LoadAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Show(new SlicerReceiverStatus { Error = "OctaGrid cannot open the folder for received files. The details are in the log." });
                throw;
            }

            while (true)
            {
                var settings = _settings.ClientSettings;
                var wanted = (settings.ReceiveSlicerFiles, settings.SlicerPort, settings.ProtectedSlicerApiKey);
                if (wanted != applied)
                {
                    applied = wanted;
                    if (listener is not null)
                    {
                        await listener.StopAsync();
                        listener = null;
                    }

                    (listener, var status) = await ListenAsync(settings, settingsThread, cancellationToken);
                    Show(status);
                }

                await _changes.Reader.ReadAsync(cancellationToken);
            }
        }
        finally
        {
            _settings.SettingsChanged -= OnSettingsChanged;
            _settings.ChangeTakenBack -= OnSettingsChanged;
            if (listener is not null)
            {
                await listener.StopAsync();
            }
        }
    }

    private async Task<(SlicerListener? Listener, SlicerReceiverStatus Status)> ListenAsync(
        ClientSettings settings, TaskScheduler settingsThread, CancellationToken cancellationToken)
    {
        if (!settings.ReceiveSlicerFiles)
        {
            return (null, SlicerReceiverStatus.Off);
        }

        string key;
        try
        {
            if (settings.ProtectedSlicerApiKey is not { } saved)
            {
                // The saved key is a change of the settings, which brings the loop back here with it.
                await Task.Factory.StartNew(() => RenewApiKeyAsync(cancellationToken), cancellationToken, TaskCreationOptions.None, settingsThread).Unwrap();
                return (null, SlicerReceiverStatus.Off);
            }

            key = _protector.Unprotect(saved, KeyPurpose);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not read or make the API key for slicers");
            return (null, new SlicerReceiverStatus { Error = "The saved API key cannot be read. Create a new one." });
        }

        var port = settings.SlicerPort;
        try
        {
            var listener = SlicerListener.Start(port, new SlicerEndpoint(_inbox, port, key, _logger), _logger);
            _logger.LogInformation("Listening for slicer uploads on port {Port}", port);
            return (listener, new SlicerReceiverStatus { Address = SlicerListener.AddressOf(port), ApiKey = key });
        }
        catch (Exception ex) when (ex is HttpListenerException or ArgumentException)
        {
            _logger.LogError(ex, "Could not listen for slicer uploads on port {Port}", port);
            return (null, new SlicerReceiverStatus
            {
                ApiKey = key,
                Error = ex is HttpListenerException { ErrorCode: AccessDenied }
                    ? $"Windows does not allow port {port}. Choose another port."
                    : $"Port {port} is used by another program. Choose another port.",
            });
        }
    }

    private void Show(SlicerReceiverStatus status)
    {
        _status = status;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSettingsChanged(object? sender, ClientSettings settings) => _changes.Writer.TryWrite(true);
}
