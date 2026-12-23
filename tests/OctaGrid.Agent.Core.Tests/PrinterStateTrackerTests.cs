using OctaGrid.Agent.Core.Link;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Notifications;

namespace OctaGrid.Agent.Core.Tests;

/// <summary>A state change is reported once per change, with the state before it.</summary>
public sealed class PrinterStateTrackerTests
{
    private static readonly Guid PrinterId = Guid.NewGuid();

    private readonly FixedTime _time = new();

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
    }
    private readonly PrinterStateTracker _tracker;

    public PrinterStateTrackerTests()
    {
        _tracker = new PrinterStateTracker(_time);
    }

    private static PrinterTelemetry Snapshot(UniversalPrinterState state, string? fileName = null) =>
        new(PrinterId) { State = state, PrintStatus = new PrintStatus { FileName = fileName } };

    [Fact]
    public void The_first_state_seen_is_a_change_without_a_previous_state()
    {
        var changed = _tracker.Observe(Snapshot(UniversalPrinterState.Printing, "benchy.gcode"));

        Assert.NotNull(changed);
        Assert.Null(changed.Previous);
        Assert.Equal(UniversalPrinterState.Printing, changed.Current);
        Assert.Equal("benchy.gcode", changed.FileName);
        Assert.Equal(_time.GetUtcNow(), changed.OccurredAt);
    }

    [Fact]
    public void A_snapshot_in_the_same_state_is_not_a_change()
    {
        _tracker.Observe(Snapshot(UniversalPrinterState.Printing));

        Assert.Null(_tracker.Observe(Snapshot(UniversalPrinterState.Printing)));
    }

    [Fact]
    public void A_new_state_is_reported_with_the_one_before_it()
    {
        _tracker.Observe(Snapshot(UniversalPrinterState.Printing));

        var changed = _tracker.Observe(Snapshot(UniversalPrinterState.Completed));

        Assert.NotNull(changed);
        Assert.Equal(UniversalPrinterState.Printing, changed.Previous);
        Assert.Equal(UniversalPrinterState.Completed, changed.Current);
    }

    [Fact]
    public void A_printer_the_agent_no_longer_runs_starts_again_without_a_previous_state()
    {
        _tracker.Observe(Snapshot(UniversalPrinterState.Printing));
        _tracker.Retain([]);

        var changed = _tracker.Observe(Snapshot(UniversalPrinterState.Printing));

        Assert.NotNull(changed);
        Assert.Null(changed.Previous);
    }

    [Fact]
    public void A_change_carries_what_the_printer_reported_about_the_print()
    {
        var changed = _tracker.Observe(new PrinterTelemetry(PrinterId)
        {
            State = UniversalPrinterState.Completed,
            PrintStatus = new PrintStatus
            {
                FileName = "benchy.gcode",
                PrintDuration = TimeSpan.FromMinutes(90),
                TotalDuration = TimeSpan.FromMinutes(95),
                Progress = 1,
                CurrentLayer = 120,
                LayersCount = 120,
                FilamentUsedMm = 4210,
            },
        });

        Assert.Equal(
            new PrintSummary
            {
                PrintDuration = TimeSpan.FromMinutes(90),
                TotalDuration = TimeSpan.FromMinutes(95),
                Progress = 1,
                CurrentLayer = 120,
                LayersCount = 120,
                FilamentUsedMm = 4210,
            },
            changed?.Print);
    }

    [Fact]
    public void A_change_without_anything_about_the_print_carries_no_summary()
    {
        Assert.Null(_tracker.Observe(Snapshot(UniversalPrinterState.Idle, "benchy.gcode"))?.Print);
    }

    [Theory]
    [InlineData(UniversalPrinterState.Failed, "Must home axis first")]
    [InlineData(UniversalPrinterState.Error, "Must home axis first")]
    [InlineData(UniversalPrinterState.Printing, null)]
    public void A_failed_print_gives_the_most_severe_condition_as_its_reason(UniversalPrinterState state, string? expected)
    {
        var changed = _tracker.Observe(new PrinterTelemetry(PrinterId)
        {
            State = state,
            Conditions =
            [
                new PrinterCondition("info", PrinterSeverity.Info, "Chamber light on"),
                new PrinterCondition("filament", PrinterSeverity.Warning, "Filament runout"),
                new PrinterCondition("print.failed", PrinterSeverity.Error, " Must home axis first "),
            ],
        });

        Assert.Equal(expected, changed?.Print?.FailureMessage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_identity_that_waits_for_the_user_is_not_why_a_print_failed(bool hasReason)
    {
        var waiting = new PrinterCondition("certificate.changed.files", PrinterSeverity.Error, "Unknown certificate") { IdentityToTrust = "AB12" };
        var reason = new PrinterCondition("print.error", PrinterSeverity.Warning, "Print error 0300-8003");

        var changed = _tracker.Observe(new PrinterTelemetry(PrinterId)
        {
            State = UniversalPrinterState.Failed,
            Conditions = hasReason ? [waiting, reason] : [waiting],
        });

        Assert.Equal(hasReason ? reason.Message : null, changed?.Print?.FailureMessage);
    }

    [Fact]
    public void A_long_failure_reason_is_cut_to_the_limit()
    {
        var changed = _tracker.Observe(new PrinterTelemetry(PrinterId)
        {
            State = UniversalPrinterState.Failed,
            Conditions = [new PrinterCondition("print.failed", PrinterSeverity.Warning, new string('x', 2000))],
        });

        Assert.Equal(PrintSummary.MaxFailureMessageLength, changed?.Print?.FailureMessage?.Length);
    }
}
