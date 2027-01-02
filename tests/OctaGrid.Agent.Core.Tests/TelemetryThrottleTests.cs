using OctaGrid.Agent.Core.Link;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Notifications;

namespace OctaGrid.Agent.Core.Tests;

public class TelemetryThrottleTests
{
    private static readonly Guid Printer = Guid.NewGuid();

    [Fact]
    public void A_late_end_of_an_earlier_interval_does_not_end_the_running_one()
    {
        var time = new CapturedTimers();
        var sent = new List<double?>();
        using var throttle = new TelemetryThrottle(r => sent.Add(r.Telemetry.Temperatures[0].Current), time);
        throttle.SetWatched([Printer]);
        throttle.Report(Report(1, UniversalPrinterState.Idle));
        var endOfFirst = time.Callbacks[^1];
        throttle.Report(Report(2, UniversalPrinterState.Printing));

        endOfFirst();
        throttle.Report(Report(3, UniversalPrinterState.Printing));
        Assert.Equal([1, 2], sent);

        time.Callbacks[^1]();
        Assert.Equal([1, 2, 3], sent);
    }

    [Fact]
    public void A_filament_change_is_sent_at_once_when_it_begins_and_when_it_ends()
    {
        var sent = new List<bool>();
        using var throttle = new TelemetryThrottle(r => sent.Add(r.Telemetry.IsChangingFilament), new CapturedTimers());
        throttle.SetWatched([Printer]);

        foreach (var changing in new[] { false, true, false })
        {
            throttle.Report(new(new PrinterTelemetry(Printer) { State = UniversalPrinterState.Idle, IsChangingFilament = changing }, Sample: null));
        }

        Assert.Equal([false, true, false], sent);
    }

    private static PrinterTelemetryReported Report(double nozzle, UniversalPrinterState state) =>
        new(new PrinterTelemetry(Printer) { State = state, Temperatures = [new TemperatureSensor(TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, nozzle)] }, Sample: null);

    /// <summary>Timers that run only when the test calls them, also after they were stopped, as a callback that was already waiting does.</summary>
    private sealed class CapturedTimers : TimeProvider
    {
        public List<Action> Callbacks { get; } = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Callbacks.Add(() => callback(state));
            return new StoppedTimer();
        }

        private sealed class StoppedTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
