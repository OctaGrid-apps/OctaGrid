using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Models;

/// <summary>A printer's live state, watched until this is disposed. Connecting until the printer has reported.</summary>
public sealed partial class WatchedPrinterState : ObservableObject, IDisposable
{
    private readonly IDisposable? _watch;

    public WatchedPrinterState(Guid printerId, PrinterWatcher? watcher)
    {
        WeakReferenceMessenger.Default.Register<PrinterTelemetryData, Guid>(this, printerId, (_, message) => State = message.Value.State);

        // Registered first, so the state that watching returns reaches this object.
        _watch = watcher?.Watch(printerId);
    }

    [ObservableProperty]
    public partial UniversalPrinterState State { get; private set; } = UniversalPrinterState.Connecting;

    public void Dispose()
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
        _watch?.Dispose();
    }
}
