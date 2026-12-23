using System.Text.Json;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// The time left in a Moonraker job. Klipper reports only elapsed time, so it is worked out from the slicer's estimate
/// (file metadata) and from how fast the job is actually going (print_duration and progress).
/// </summary>
public class MoonrakerPrintTimeTests
{
    private sealed class RecordingSink : ITelemetrySink
    {
        public List<PrinterTelemetry> Sent { get; } = [];

        public void Send(PrinterTelemetry telemetry) => Sent.Add(telemetry);
    }

    private static JsonElement Json(string json) => JsonElement.Parse(json);

    private static (MoonrakerListener Listener, RecordingSink Sink) Printing(string fileName = "a.gcode")
    {
        var sink = new RecordingSink();
        var listener = new MoonrakerListener(Guid.NewGuid(), sink);
        listener.OnStatusQueried(Json("""{"status":{"print_stats":{"filename":"FILE","state":"printing"}}}""".Replace("FILE", fileName)));
        return (listener, sink);
    }

    private static TimeSpan? RemainingTime(RecordingSink sink) => sink.Sent[^1].PrintStatus.RemainingTime;

    [Fact]
    public void Before_any_progress_the_slicer_estimate_less_the_elapsed_time_is_left()
    {
        var (listener, sink) = Printing();
        listener.OnFileMetadata("a.gcode", 3600);

        listener.OnStatusUpdate(Json("""{"print_stats":{"print_duration":600.0},"display_status":{"progress":0.0}}"""), 1);

        Assert.Equal(TimeSpan.FromSeconds(3000), RemainingTime(sink));
    }

    [Fact]
    public void Without_a_slicer_estimate_the_time_left_follows_the_progress()
    {
        var (listener, sink) = Printing();

        listener.OnStatusUpdate(Json("""{"print_stats":{"print_duration":1200.0},"display_status":{"progress":0.25}}"""), 1);

        Assert.Equal(TimeSpan.FromSeconds(3600), RemainingTime(sink));
    }

    [Fact]
    public void The_further_the_job_the_more_the_actual_pace_counts()
    {
        // Sliced for 1h, but a quarter took 30 min: the slicer says 30 min are left, the pace says 90 min.
        var (listener, sink) = Printing();
        listener.OnFileMetadata("a.gcode", 3600);

        listener.OnStatusUpdate(Json("""{"print_stats":{"print_duration":1800.0},"display_status":{"progress":0.25}}"""), 1);

        Assert.Equal(TimeSpan.FromSeconds(0.75 * 1800 + 0.25 * 5400), RemainingTime(sink));
    }

    [Fact]
    public void A_job_running_longer_than_its_slicer_estimate_has_nothing_left_by_that_estimate()
    {
        var (listener, sink) = Printing();
        listener.OnFileMetadata("a.gcode", 600);

        listener.OnStatusUpdate(Json("""{"print_stats":{"print_duration":900.0},"display_status":{"progress":0.0}}"""), 1);

        Assert.Equal(TimeSpan.Zero, RemainingTime(sink));
    }

    [Fact]
    public void A_paused_job_keeps_its_time_left()
    {
        var (listener, sink) = Printing();
        listener.OnStatusUpdate(Json("""{"print_stats":{"print_duration":1200.0},"display_status":{"progress":0.25}}"""), 1);

        listener.OnStatusUpdate(Json("""{"print_stats":{"state":"paused"}}"""), 2);

        Assert.Equal(TimeSpan.FromSeconds(3600), RemainingTime(sink));
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("cancelled")]
    [InlineData("error")]
    [InlineData("standby")]
    public void The_time_left_counts_only_while_a_job_runs(string state)
    {
        var (listener, sink) = Printing();
        listener.OnStatusUpdate(Json("""{"print_stats":{"print_duration":1200.0},"display_status":{"progress":0.25}}"""), 1);

        listener.OnStatusUpdate(Json("""{"print_stats":{"state":"STATE"}}""".Replace("STATE", state)), 2);

        Assert.Null(RemainingTime(sink));
    }

    [Fact]
    public void The_estimate_of_another_file_is_not_used()
    {
        var (listener, sink) = Printing("b.gcode");
        listener.OnFileMetadata("a.gcode", 3600);

        listener.OnStatusUpdate(Json("""{"print_stats":{"print_duration":600.0},"display_status":{"progress":0.0}}"""), 1);

        Assert.Null(RemainingTime(sink));
    }

    [Fact]
    public void A_new_file_drops_the_previous_files_estimate()
    {
        var (listener, sink) = Printing();
        listener.OnFileMetadata("a.gcode", 3600);

        listener.OnStatusUpdate(Json("""{"print_stats":{"filename":"b.gcode","print_duration":0.0},"display_status":{"progress":0.0}}"""), 1);

        Assert.Null(RemainingTime(sink));
    }

    [Fact]
    public void A_job_sliced_for_more_than_a_day_gets_its_time_left()
    {
        var (listener, sink) = Printing();
        listener.OnFileMetadata("a.gcode", TimeSpan.FromHours(30).TotalSeconds);

        listener.OnStatusUpdate(Json("""{"print_stats":{"print_duration":3600.0},"display_status":{"progress":0.0}}"""), 1);

        Assert.Equal(TimeSpan.FromHours(29), RemainingTime(sink));
    }

    [Fact]
    public void A_job_running_longer_than_a_day_keeps_reporting_its_elapsed_times()
    {
        var (listener, sink) = Printing();

        listener.OnStatusUpdate(Json("""{"print_stats":{"print_duration":90000.0,"total_duration":93600.0}}"""), 1);
        listener.OnStatusUpdate(Json("""{"print_stats":{"print_duration":90060.0},"display_status":{"progress":0.9}}"""), 2);

        var status = sink.Sent[^1].PrintStatus;
        Assert.Equal(TimeSpan.FromSeconds(90060), status.PrintDuration);
        Assert.Equal(TimeSpan.FromHours(26), status.TotalDuration);
        Assert.Equal(0.9, status.Progress);
    }

    [Fact]
    public void Before_klipper_reports_them_the_elapsed_times_are_unknown()
    {
        var (_, sink) = Printing();

        Assert.Null(sink.Sent[^1].PrintStatus.PrintDuration);
        Assert.Null(sink.Sent[^1].PrintStatus.TotalDuration);
        Assert.Null(sink.Sent[^1].PrintStatus.FilamentUsedMm);
    }

    [Theory]
    [InlineData("1e999")]
    [InlineData("1e300")]
    public void A_time_left_no_duration_can_hold_is_unknown_and_the_update_still_arrives(string elapsed)
    {
        var (listener, sink) = Printing();

        listener.OnStatusUpdate(Json("""{"print_stats":{"print_duration":ELAPSED},"display_status":{"progress":0.25}}""".Replace("ELAPSED", elapsed)), 1);

        Assert.Null(RemainingTime(sink));
        Assert.Equal(0.25, sink.Sent[^1].PrintStatus.Progress);
    }

    [Fact]
    public void The_filament_a_job_used_is_reported_in_whole_millimetres_and_kept_between_updates()
    {
        var (listener, sink) = Printing();

        listener.OnStatusUpdate(Json("""{"print_stats":{"filament_used":4210.73}}"""), 1);
        listener.OnStatusUpdate(Json("""{"print_stats":{"print_duration":600.0}}"""), 2);

        Assert.Equal(4211, sink.Sent[^1].PrintStatus.FilamentUsedMm);
    }
}
