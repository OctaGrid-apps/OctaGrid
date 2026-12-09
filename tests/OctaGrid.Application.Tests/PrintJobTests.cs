using OctaGrid.Data.Events;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Application.Tests;

/// <summary>The print job aggregate: which printer states start and end a job, and the events it raises.</summary>
public sealed class PrintJobTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid PrinterId = Guid.NewGuid();
    private static readonly Guid WorkspaceId = Guid.NewGuid();
    private const string PrinterName = "X1C";

    private static PrintJob? Follow(PrintJob? running, UniversalPrinterState state, string? fileName = null, int minutes = 0) =>
        Follow(running, new PrinterObservation(state, At.AddMinutes(minutes)) { Previous = UniversalPrinterState.Idle, FileName = fileName });

    private static PrintJob? Follow(PrintJob? running, PrinterObservation observation) =>
        PrintJob.Follow(running, WorkspaceId, PrinterId, PrinterName, observation);

    private static PrinterObservation Seen(UniversalPrinterState state, int minutes, UniversalPrinterState? previous = UniversalPrinterState.Printing) =>
        new(state, At.AddMinutes(minutes)) { Previous = previous, FileName = "benchy.gcode" };

    private static PrintJob Running(string? fileName = "benchy.gcode") => Follow(null, UniversalPrinterState.Printing, fileName)!;

    [Theory]
    [InlineData(UniversalPrinterState.Printing)]
    [InlineData(UniversalPrinterState.Paused)]
    public void Printing_without_a_running_job_starts_one(UniversalPrinterState state)
    {
        var job = Follow(null, state, "benchy.gcode");

        Assert.NotNull(job);
        Assert.True(job.IsRunning);
        Assert.Equal(PrinterName, job.PrinterName);
        var started = Assert.IsType<PrintJobStarted>(Assert.Single(job.DomainEvents));
        Assert.Equal(new PrintJobStarted(job.Id, WorkspaceId, PrinterId, "benchy.gcode") { EventId = started.EventId, OccurredAt = At }, started);
    }

    [Theory]
    [InlineData(UniversalPrinterState.Idle)]
    [InlineData(UniversalPrinterState.Preparing)]
    [InlineData(UniversalPrinterState.Completed)]
    [InlineData(UniversalPrinterState.Offline)]
    [InlineData(UniversalPrinterState.Connecting)]
    [InlineData(UniversalPrinterState.Error)]
    public void Other_states_without_a_running_job_start_nothing(UniversalPrinterState state)
    {
        Assert.Null(Follow(null, state));
    }

    [Theory]
    [InlineData(UniversalPrinterState.Completed, PrintJobOutcome.Completed)]
    [InlineData(UniversalPrinterState.Failed, PrintJobOutcome.Failed)]
    [InlineData(UniversalPrinterState.Error, PrintJobOutcome.Failed)]
    [InlineData(UniversalPrinterState.Cancelled, PrintJobOutcome.Cancelled)]
    [InlineData(UniversalPrinterState.Idle, PrintJobOutcome.Unknown)]
    public void An_end_state_ends_the_running_job(UniversalPrinterState state, PrintJobOutcome outcome)
    {
        var job = Running();

        Assert.Null(Follow(job, state, minutes: 90));

        Assert.Equal(outcome, job.Outcome);
        Assert.Equal(At.AddMinutes(90), job.EndedAt);
        var finished = Assert.IsType<PrintJobFinished>(job.DomainEvents[^1]);
        Assert.Equal(outcome, finished.Outcome);
        Assert.Equal(At, finished.StartedAt);
        Assert.Equal(At.AddMinutes(90), finished.OccurredAt);
    }

    [Theory]
    [InlineData(UniversalPrinterState.Offline)]
    [InlineData(UniversalPrinterState.Connecting)]
    [InlineData(UniversalPrinterState.Preparing)]
    [InlineData(UniversalPrinterState.Paused)]
    [InlineData(UniversalPrinterState.Printing)]
    public void A_printer_that_drops_off_or_pauses_keeps_its_job_running(UniversalPrinterState state)
    {
        var job = Running();

        Assert.Null(Follow(job, state, "benchy.gcode", minutes: 5));

        Assert.True(job.IsRunning);
        Assert.Single(job.DomainEvents);
    }

    [Fact]
    public void Printing_another_file_ends_the_job_as_unknown_and_starts_a_new_one()
    {
        var job = Running("benchy.gcode");

        var next = Follow(job, UniversalPrinterState.Printing, "boat.gcode", minutes: 30);

        Assert.Equal(PrintJobOutcome.Unknown, job.Outcome);
        Assert.NotNull(next);
        Assert.Equal("boat.gcode", next.FileName);
        Assert.True(next.IsRunning);
    }

    [Fact]
    public void A_file_name_reported_after_the_start_is_kept_on_the_job()
    {
        var job = Running(fileName: null);

        Assert.Null(Follow(job, UniversalPrinterState.Printing, "benchy.gcode", minutes: 1));

        Assert.Equal("benchy.gcode", job.FileName);
        Assert.True(job.IsRunning);
    }

    [Fact]
    public void A_job_cannot_end_twice()
    {
        var job = Running();
        job.Finish(PrintJobOutcome.Completed, At.AddMinutes(1));

        Assert.Throws<InvalidOperationException>(() => job.Finish(PrintJobOutcome.Failed, At.AddMinutes(2)));
    }

    [Fact]
    public void An_end_reported_before_the_start_by_a_skewed_clock_ends_at_the_start()
    {
        var job = Running();

        job.Finish(PrintJobOutcome.Completed, At.AddMinutes(-5));

        Assert.Equal(At, job.EndedAt);
    }

    [Fact]
    public void A_start_seen_as_it_happens_is_observed_and_not_back_dated()
    {
        var job = Follow(null, Seen(UniversalPrinterState.Printing, 0, previous: UniversalPrinterState.Preparing) with
        {
            TotalDuration = TimeSpan.FromMinutes(30),
        });

        Assert.NotNull(job);
        Assert.True(job.StartObserved);
        Assert.Equal(At, job.StartedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(UniversalPrinterState.Offline)]
    [InlineData(UniversalPrinterState.Connecting)]
    public void A_print_found_running_after_a_gap_is_recorded_from_when_the_printer_says_it_started(UniversalPrinterState? previous)
    {
        var job = Follow(null, Seen(UniversalPrinterState.Printing, 60, previous) with { TotalDuration = TimeSpan.FromMinutes(45) });

        Assert.NotNull(job);
        Assert.False(job.StartObserved);
        Assert.Equal(At.AddMinutes(15), job.StartedAt);
        Assert.Equal(At.AddMinutes(15), Assert.IsType<PrintJobStarted>(Assert.Single(job.DomainEvents)).OccurredAt);
    }

    [Fact]
    public void A_print_found_running_after_a_gap_without_an_elapsed_time_starts_when_it_was_first_seen()
    {
        var job = Follow(null, Seen(UniversalPrinterState.Printing, 60, previous: null));

        Assert.NotNull(job);
        Assert.False(job.StartObserved);
        Assert.Equal(At.AddMinutes(60), job.StartedAt);
    }

    [Fact]
    public void A_print_found_ended_after_a_gap_keeps_its_outcome_and_ends_when_its_elapsed_time_says()
    {
        var job = Running();

        Follow(job, Seen(UniversalPrinterState.Completed, 300, previous: null) with
        {
            PrintDuration = TimeSpan.FromMinutes(85),
            TotalDuration = TimeSpan.FromMinutes(90),
        });

        Assert.Equal(PrintJobOutcome.Completed, job.Outcome);
        Assert.False(job.EndObserved);
        Assert.Equal(At.AddMinutes(90), job.EndedAt);
        Assert.Equal(TimeSpan.FromMinutes(85), job.PrintDuration);
    }

    [Fact]
    public void An_end_seen_as_it_happens_is_observed()
    {
        var job = Running();

        Follow(job, Seen(UniversalPrinterState.Cancelled, 20) with { TotalDuration = TimeSpan.FromMinutes(5) });

        Assert.True(job.EndObserved);
        Assert.Equal(At.AddMinutes(20), job.EndedAt);
    }

    [Fact]
    public void The_same_file_found_started_again_after_a_gap_ends_the_old_job_and_starts_a_new_one()
    {
        var job = Running();

        var next = Follow(job, Seen(UniversalPrinterState.Printing, 300, previous: null) with { TotalDuration = TimeSpan.FromMinutes(20) });

        Assert.Equal(PrintJobOutcome.Unknown, job.Outcome);
        Assert.False(job.EndObserved);
        Assert.Equal(At.AddMinutes(280), job.EndedAt);
        Assert.NotNull(next);
        Assert.Equal(At.AddMinutes(280), next.StartedAt);
        Assert.False(next.StartObserved);
    }

    [Fact]
    public void The_same_print_found_still_running_after_a_gap_keeps_its_job()
    {
        var job = Running();

        var next = Follow(job, Seen(UniversalPrinterState.Printing, 300, previous: null) with { TotalDuration = TimeSpan.FromMinutes(302) });

        Assert.Null(next);
        Assert.True(job.IsRunning);
        Assert.Equal(At, job.StartedAt);
    }

    [Fact]
    public void Pauses_are_left_out_of_the_print_time_when_the_printer_does_not_report_it()
    {
        var job = Running();

        Follow(job, Seen(UniversalPrinterState.Paused, 30));
        Follow(job, Seen(UniversalPrinterState.Printing, 40, previous: UniversalPrinterState.Paused));
        Follow(job, Seen(UniversalPrinterState.Paused, 60));
        Follow(job, Seen(UniversalPrinterState.Completed, 75, previous: UniversalPrinterState.Paused));

        Assert.Equal(TimeSpan.FromMinutes(25), job.PausedFor);
        Assert.Null(job.PausedSince);
        Assert.Equal(TimeSpan.FromMinutes(50), job.PrintDuration);
        Assert.Equal(TimeSpan.FromMinutes(50), Assert.IsType<PrintJobFinished>(job.DomainEvents[^1]).PrintDuration);
    }

    [Fact]
    public void The_print_time_and_figures_the_printer_reports_at_the_end_are_kept()
    {
        var job = Running();

        Follow(job, Seen(UniversalPrinterState.Failed, 95, previous: UniversalPrinterState.Printing) with
        {
            PrintDuration = TimeSpan.FromMinutes(88),
            Progress = 0.62,
            CurrentLayer = 74,
            LayersCount = 120,
            FilamentUsedMm = 2610,
            FailureMessage = " Heater extruder not heating at expected rate ",
        });

        Assert.Equal(PrintJobOutcome.Failed, job.Outcome);
        Assert.Equal(TimeSpan.FromMinutes(88), job.PrintDuration);
        Assert.Equal(0.62, job.Progress);
        Assert.Equal(74, job.CurrentLayer);
        Assert.Equal(120, job.LayersCount);
        Assert.Equal(2610, job.FilamentUsedMm);
        Assert.Equal("Heater extruder not heating at expected rate", job.FailureMessage);
        Assert.Equal(2610, Assert.IsType<PrintJobFinished>(job.DomainEvents[^1]).FilamentUsedMm);
    }

    [Fact]
    public void Going_idle_ends_the_job_with_what_was_last_known_not_with_the_figures_reset_on_the_way()
    {
        var job = Running();
        Follow(job, Seen(UniversalPrinterState.Paused, 30) with { Progress = 0.4, FilamentUsedMm = 1500, PrintDuration = TimeSpan.FromMinutes(29) });

        Follow(job, Seen(UniversalPrinterState.Idle, 50, previous: UniversalPrinterState.Paused) with { Progress = 0, FilamentUsedMm = 0 });

        Assert.Equal(PrintJobOutcome.Unknown, job.Outcome);
        Assert.Equal(0.4, job.Progress);
        Assert.Equal(1500, job.FilamentUsedMm);
        Assert.Equal(TimeSpan.FromMinutes(29), job.PrintDuration);
    }

    [Fact]
    public void A_print_that_went_offline_and_came_back_idle_keeps_the_print_time_last_reported()
    {
        var job = Running();
        Follow(job, Seen(UniversalPrinterState.Paused, 60) with { PrintDuration = TimeSpan.FromMinutes(58) });

        // Offline over a weekend: no state change reaches the job, then the printer is back and idle.
        Follow(job, Seen(UniversalPrinterState.Idle, 60 * 60, previous: UniversalPrinterState.Offline));

        Assert.Equal(PrintJobOutcome.Unknown, job.Outcome);
        Assert.False(job.EndObserved);
        Assert.Equal(TimeSpan.FromMinutes(58), job.PrintDuration);
        Assert.Equal(TimeSpan.FromMinutes(58), Assert.IsType<PrintJobFinished>(job.DomainEvents[^1]).PrintDuration);
    }

    [Fact]
    public void An_unseen_end_of_a_print_whose_printer_never_reported_its_time_leaves_the_time_unknown()
    {
        var job = Running();

        Follow(job, Seen(UniversalPrinterState.Completed, 60 * 60, previous: UniversalPrinterState.Offline));

        Assert.False(job.EndObserved);
        Assert.Null(job.PrintDuration);
    }

    [Fact]
    public void Ending_a_job_without_seeing_its_end_keeps_the_print_time_last_reported()
    {
        var job = Running();
        Follow(job, Seen(UniversalPrinterState.Paused, 60) with { PrintDuration = TimeSpan.FromMinutes(58) });

        job.Finish(PrintJobOutcome.Unknown, At.AddDays(3), endObserved: false);

        Assert.Equal(TimeSpan.FromMinutes(58), job.PrintDuration);
    }

    [Fact]
    public void Values_out_of_bounds_are_not_kept()
    {
        var job = Running();

        Follow(job, Seen(UniversalPrinterState.Failed, 10) with
        {
            PrintDuration = TimeSpan.FromMinutes(-3),
            TotalDuration = TimeSpan.FromDays(400),
            Progress = double.NaN,
            CurrentLayer = -1,
            LayersCount = 0,
            FilamentUsedMm = double.PositiveInfinity,
            FailureMessage = new string('x', 2000),
        });

        Assert.Equal(TimeSpan.FromMinutes(10), job.PrintDuration);
        Assert.Null(job.Progress);
        Assert.Null(job.CurrentLayer);
        Assert.Null(job.LayersCount);
        Assert.Null(job.FilamentUsedMm);
        Assert.Equal(PrintJob.MaxFailureMessageLength, job.FailureMessage?.Length);
    }

    [Fact]
    public void A_progress_above_one_is_kept_as_done()
    {
        var job = Running();

        Follow(job, Seen(UniversalPrinterState.Completed, 10) with { Progress = 1.0004 });

        Assert.Equal(1, job.Progress);
    }

    [Fact]
    public void Another_print_found_ended_after_a_gap_is_recorded_with_its_outcome_and_ends_the_old_job_as_unknown()
    {
        var job = Running("a.gcode");

        var other = Follow(job, new PrinterObservation(UniversalPrinterState.Completed, At.AddMinutes(300))
        {
            Previous = null,
            FileName = "b.gcode",
            PrintDuration = TimeSpan.FromMinutes(28),
            TotalDuration = TimeSpan.FromMinutes(30),
            FilamentUsedMm = 900,
        });

        Assert.Equal(PrintJobOutcome.Unknown, job.Outcome);
        Assert.False(job.EndObserved);
        Assert.Equal(At.AddMinutes(270), job.EndedAt);
        Assert.NotNull(other);
        Assert.Equal("b.gcode", other.FileName);
        Assert.Equal(PrintJobOutcome.Completed, other.Outcome);
        Assert.False(other.StartObserved);
        Assert.False(other.EndObserved);
        Assert.Equal(At.AddMinutes(270), other.StartedAt);
        Assert.Equal(At.AddMinutes(300), other.EndedAt);
        Assert.Equal(TimeSpan.FromMinutes(28), other.PrintDuration);
        Assert.Equal(900, other.FilamentUsedMm);
        Assert.Collection(other.DomainEvents,
            e => Assert.IsType<PrintJobStarted>(e),
            e => Assert.Equal(PrintJobOutcome.Completed, Assert.IsType<PrintJobFinished>(e).Outcome));
    }

    [Fact]
    public void Another_print_found_ended_without_an_elapsed_time_is_recorded_without_inventing_its_time()
    {
        var job = Running("a.gcode");

        var other = Follow(job, new PrinterObservation(UniversalPrinterState.Failed, At.AddMinutes(300))
        {
            Previous = UniversalPrinterState.Offline,
            FileName = "b.gcode",
        });

        Assert.NotNull(other);
        Assert.Equal(PrintJobOutcome.Failed, other.Outcome);
        Assert.Equal(At.AddMinutes(300), other.StartedAt);
        Assert.Equal(At.AddMinutes(300), other.EndedAt);
        Assert.Null(other.PrintDuration);
        Assert.Equal(At.AddMinutes(300), job.EndedAt);
    }

    [Fact]
    public void An_unseen_start_leaves_the_time_unknown_when_the_printer_never_reported_it()
    {
        var job = Follow(null, Seen(UniversalPrinterState.Printing, 60, previous: null))!;

        Follow(job, Seen(UniversalPrinterState.Completed, 120));

        Assert.True(job.EndObserved);
        Assert.Null(job.PrintDuration);
    }

    [Fact]
    public void An_end_after_a_gap_is_not_worked_out_from_a_start_that_was_only_first_seen()
    {
        // First seen at 10:00 without an elapsed time, although it began at 09:00.
        var job = Follow(null, Seen(UniversalPrinterState.Printing, 60, previous: null))!;

        // It ends at 11:00 after 2 h in all; the agent sees that at 14:00.
        Follow(job, Seen(UniversalPrinterState.Completed, 300, previous: UniversalPrinterState.Offline) with
        {
            TotalDuration = TimeSpan.FromHours(2),
        });

        Assert.False(job.StartedAtFromElapsed);
        Assert.False(job.EndObserved);
        Assert.Equal(At.AddMinutes(300), job.EndedAt);
    }

    [Fact]
    public void An_end_after_a_gap_is_worked_out_from_a_start_that_was_worked_out_from_elapsed_time()
    {
        var job = Follow(null, Seen(UniversalPrinterState.Printing, 60, previous: null) with { TotalDuration = TimeSpan.FromHours(1) })!;

        Follow(job, Seen(UniversalPrinterState.Completed, 300, previous: UniversalPrinterState.Offline) with
        {
            TotalDuration = TimeSpan.FromHours(2),
        });

        Assert.True(job.StartedAtFromElapsed);
        Assert.Equal(At, job.StartedAt);
        Assert.Equal(At.AddMinutes(120), job.EndedAt);
    }

    private static PrintFileDetails Details(
        double? grams = 20, double? mm = null, string? material = "PLA", IReadOnlyList<string>? colors = null, long size = 2048, double? seconds = 3600) =>
        new("benchy.gcode.3mf", size, At, seconds is { } s ? TimeSpan.FromSeconds(s) : null, grams, mm, material, colors ?? ["ff0000"]);

    [Theory]
    [InlineData(UniversalPrinterState.Cancelled, 0.4, 8)]
    [InlineData(UniversalPrinterState.Failed, 0.25, 5)]
    [InlineData(UniversalPrinterState.Completed, 0.99, 20)]
    public void Without_a_measured_length_the_filament_is_the_planned_weight_times_how_far_it_got(
        UniversalPrinterState end, double progress, double grams)
    {
        var job = Running();
        job.RecordFileDetails(Details(grams: 20));

        Follow(job, Seen(end, 30) with { Progress = progress });

        Assert.Equal(grams, job.FilamentUsedGrams!.Value, precision: 6);
        Assert.True(job.FilamentUsedEstimated);
    }

    [Fact]
    public void A_measured_length_is_weighed_with_the_files_grams_per_millimetre_and_stays_measured()
    {
        var job = Running();
        job.RecordFileDetails(Details(grams: 12.5, mm: 4100));

        Follow(job, Seen(UniversalPrinterState.Cancelled, 30) with { Progress = 0.9, FilamentUsedMm = 2050 });

        Assert.Equal(6.25, job.FilamentUsedGrams!.Value, precision: 6);
        Assert.False(job.FilamentUsedEstimated);
    }

    [Fact]
    public void Details_that_arrive_after_the_end_still_weigh_the_filament_and_a_running_job_has_no_weight_yet()
    {
        var running = Running();
        running.RecordFileDetails(Details(grams: 20));
        var ended = Running();
        Follow(ended, Seen(UniversalPrinterState.Cancelled, 30) with { Progress = 0.5 });

        ended.RecordFileDetails(Details(grams: 20));

        Assert.Null(running.FilamentUsedGrams);
        Assert.Null(running.FilamentUsedEstimated);
        Assert.Equal(10, ended.FilamentUsedGrams);
        Assert.True(ended.FileDetailsRecorded);
        Assert.Contains(ended.DomainEvents, e => e is PrintJobDetailsRecorded);
    }

    [Fact]
    public void A_file_without_details_is_recorded_as_asked_for_and_leaves_the_weight_unknown()
    {
        var job = Running();
        job.RecordFileDetails(null);
        Follow(job, Seen(UniversalPrinterState.Completed, 30) with { FilamentUsedMm = 2050 });

        Assert.True(job.FileDetailsRecorded);
        Assert.Null(job.FilamentUsedGrams);
        Assert.Equal(2050, job.FilamentUsedMm);
    }

    [Fact]
    public void Details_are_kept_within_bounds_and_colours_are_kept_upper_case()
    {
        var job = Running();

        job.RecordFileDetails(Details(
            grams: double.NaN, mm: -5, material: new string('x', PrintJob.MaxMaterialTypeLength + 1),
            colors: ["00ff7f", "red", "#00FF00", "12345G", .. Enumerable.Repeat("ABCDEF", PrintJob.MaxColors)], size: -1, seconds: -60));

        Assert.Equal((null, null, null, null, null), (job.PlannedFilamentGrams, job.PlannedFilamentMm, job.MaterialType, job.FileSize, job.PlannedDuration));
        Assert.Equal(["00FF7F", .. Enumerable.Repeat("ABCDEF", PrintJob.MaxColors - 1)], job.Colors);

        job.RecordFileDetails(Details(grams: 20_000, material: "  PLA, PETG  ", colors: []));

        Assert.Null(job.PlannedFilamentGrams);
        Assert.Equal("PLA, PETG", job.MaterialType);
        Assert.Empty(job.Colors);
    }
}
