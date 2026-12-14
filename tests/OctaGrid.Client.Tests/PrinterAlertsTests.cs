using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Client.Tests;

/// <summary>Which printer events reach the user through Windows while the window is hidden.</summary>
public class PrinterAlertsTests
{
    private sealed class RecordingNotifications : ISystemNotifications
    {
        private readonly TaskCompletionSource<(string Title, string Message)> _first = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public event EventHandler? Activated
        {
            add { }
            remove { }
        }

        public int Count { get; private set; }

        public Task<(string Title, string Message)> First => _first.Task;

        public void Show(string title, string message)
        {
            Count++;
            _first.TrySetResult((title, message));
        }
    }

    private static PrinterEvent StateChanged(UniversalPrinterState state, PrinterSeverity severity = PrinterSeverity.Info) =>
        new(1, DateTimeOffset.UnixEpoch, severity, "state.changed", $"State changed to {state}.") { State = state };

    private static PrinterEvent Condition(PrinterSeverity severity, string message = "Filament ran out") =>
        new(1, DateTimeOffset.UnixEpoch, severity, "filament.runout", message);

    public static TheoryData<PrinterEvent, UniversalPrinterState?, string?> Events => new()
    {
        { StateChanged(UniversalPrinterState.Completed), UniversalPrinterState.Printing, "Print finished." },
        { StateChanged(UniversalPrinterState.Failed, PrinterSeverity.Warning), UniversalPrinterState.Printing, "Print failed." },
        { StateChanged(UniversalPrinterState.Paused), UniversalPrinterState.Printing, "Print paused." },
        { StateChanged(UniversalPrinterState.Error, PrinterSeverity.Error), UniversalPrinterState.Paused, "The printer reports an error." },
        { Condition(PrinterSeverity.Warning), UniversalPrinterState.Printing, "Filament ran out" },
        // What a printer is in when the app connects to it is not news.
        { StateChanged(UniversalPrinterState.Completed), null, null },
        { StateChanged(UniversalPrinterState.Completed), UniversalPrinterState.Offline, null },
        { StateChanged(UniversalPrinterState.Error, PrinterSeverity.Error), UniversalPrinterState.Idle, null },
        // Nor are ordinary states, warnings while idle, information, or the agent skipping events.
        { StateChanged(UniversalPrinterState.Cancelled), UniversalPrinterState.Printing, null },
        { StateChanged(UniversalPrinterState.Offline, PrinterSeverity.Warning), UniversalPrinterState.Printing, null },
        { Condition(PrinterSeverity.Warning), UniversalPrinterState.Idle, null },
        { Condition(PrinterSeverity.Info), UniversalPrinterState.Printing, null },
        { new PrinterEvent(1, DateTimeOffset.UnixEpoch, PrinterSeverity.Warning, "events.suppressed", "3 events were skipped"), UniversalPrinterState.Printing, null },
    };

    [Theory]
    [MemberData(nameof(Events))]
    public void Describe_tells_only_what_ends_or_interrupts_a_print(PrinterEvent printerEvent, UniversalPrinterState? previous, string? expected)
    {
        Assert.Equal(expected, PrinterAlerts.Describe(printerEvent, previous));
    }

    private static (PrinterAlerts Alerts, RecordingNotifications Notifications, Guid PrinterId) Create()
    {
        var printers = new DashboardFilterTests.FakePrintersClient(("Voron", "moonraker"));
        var store = new InMemorySettingsStore();
        var state = new ApplicationState(store) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Default" } };
        var notifications = new RecordingNotifications();
        return (new PrinterAlerts(notifications, printers, state: state), notifications, printers.Printers[0].Id);
    }

    [Fact]
    public async Task A_print_that_finishes_while_the_window_is_hidden_is_told_with_the_printer_name()
    {
        var (alerts, notifications, printerId) = Create();
        alerts.IsAppInBackground = true;

        alerts.Handle(new PrinterEventRecorded(printerId, Guid.NewGuid(), StateChanged(UniversalPrinterState.Printing)));
        alerts.Handle(new PrinterEventRecorded(printerId, Guid.NewGuid(), StateChanged(UniversalPrinterState.Completed)));

        Assert.Equal(("Voron", "Print finished."), await notifications.First.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal(1, notifications.Count);
    }

    [Fact]
    public async Task A_print_that_finishes_after_the_connection_dropped_for_a_moment_is_still_told()
    {
        var (alerts, notifications, printerId) = Create();
        alerts.IsAppInBackground = true;

        alerts.Handle(new PrinterEventRecorded(printerId, Guid.NewGuid(), StateChanged(UniversalPrinterState.Printing)));
        alerts.Handle(new PrinterEventRecorded(printerId, Guid.NewGuid(), StateChanged(UniversalPrinterState.Offline, PrinterSeverity.Warning)));
        alerts.Handle(new PrinterEventRecorded(printerId, Guid.NewGuid(), StateChanged(UniversalPrinterState.Completed)));

        Assert.Equal(("Voron", "Print finished."), await notifications.First.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal(1, notifications.Count);
    }

    [Fact]
    public void Nothing_is_shown_while_the_window_is_open_but_the_print_is_still_followed()
    {
        var (alerts, notifications, printerId) = Create();

        alerts.Handle(new PrinterEventRecorded(printerId, Guid.NewGuid(), StateChanged(UniversalPrinterState.Printing)));
        alerts.Handle(new PrinterEventRecorded(printerId, Guid.NewGuid(), StateChanged(UniversalPrinterState.Completed)));

        Assert.Equal(0, notifications.Count);
    }
}
