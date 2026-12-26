using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Events;
using OctaGrid.Application.Services;
using OctaGrid.Application.Telemetry;
using OctaGrid.Data.Events;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Notifications;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Tests;

/// <summary>
/// From an agent's state change to a delivered domain event: the recorder turns changes into print jobs, the jobs'
/// events are saved to the outbox with them, and the dispatcher hands them to the handlers in order.
/// </summary>
public sealed class PrinterStateRecordingTests : IAsyncDisposable
{
    private static readonly DateTimeOffset At = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private readonly AgentLinkFixture _fixture = new();
    private readonly RecordingHandler _handler = new();
    private readonly ConnectorPublisher _published;
    private readonly ServiceProvider _services;
    private IInterceptor? _meanwhile;

    public PrinterStateRecordingTests()
    {
        _published = new ConnectorPublisher(_fixture.Connectors);
        var services = new ServiceCollection();
        services.AddScoped(sp => _fixture.NewContext(sp.GetRequiredService<OutboxDispatcher>(), interceptor: _meanwhile));
        services.AddScoped<PrinterStateService>();
        services.AddSingleton<IDomainEventHandler>(_handler);
        services.AddSingleton<IAgentLink>(_fixture.Link);
        services.AddSingleton(_fixture.Connectors);
        services.AddSingleton<IMessagePublisher>(_published);
        services.AddSingleton<OutboxDispatcher>();
        services.AddSingleton<PrinterStateRecorder>();
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        _fixture.Dispose();
    }

    private OutboxDispatcher Outbox => _services.GetRequiredService<OutboxDispatcher>();

    private PrinterStateRecorder Recorder => _services.GetRequiredService<PrinterStateRecorder>();

    private async Task Report(Guid printerId, UniversalPrinterState state, string? fileName = null, int minutes = 0, Guid? agentId = null)
    {
        _fixture.Link.Notify(agentId ?? _fixture.AgentId, new PrinterStateChanged(printerId, null, state, fileName, At.AddMinutes(minutes)));
        await Recorder.RecordQueuedAsync(CancellationToken.None);
    }

    private async Task Report(PrinterStateChanged change)
    {
        _fixture.Link.Notify(_fixture.AgentId, change);
        await Recorder.RecordQueuedAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Reported_connectors_are_kept_before_clients_are_told_and_clients_are_told_only_of_changes()
    {
        using var listening = Recorder.Start();
        foreach (var version in new[] { "1.0.0", "1.0.0", "2.0.0" })
        {
            _fixture.Link.Notify(_fixture.AgentId, new ConnectorsChanged([
                new ConnectorDescriptor("acme.printer", "Acme", version, "Acme", ConnectorCapabilities.None, [new SettingField("url", "Address")])]));
            await Recorder.RecordQueuedAsync(CancellationToken.None);
        }

        Assert.All(_published.Told, t => Assert.Equal(_fixture.AgentId, t.AgentId));
        var read = await Task.WhenAll(_published.Told.Select(t => t.Read));
        Assert.Equal(["1.0.0", "2.0.0"], read.Select(connectors => Assert.Single(connectors).Version));
        Assert.Empty(_fixture.Link.Sent);
    }

    private List<PrintJob> Jobs()
    {
        using var context = _fixture.NewContext();
        return context.PrintJobs.AsNoTracking().ToList();
    }

    // Print job events only: the printer events saved with the printer are delivered by CreatePrinter.
    private List<OutboxMessage> Outboxed()
    {
        using var context = _fixture.NewContext();
        return context.OutboxMessages.AsNoTracking()
            .Where(m => m.Type.StartsWith("print-job."))
            .OrderBy(m => m.Sequence)
            .ToList();
    }

    /// <summary>Creates a printer and delivers its own events, so a test starts with an empty outbox.</summary>
    private async Task<PrinterResponse> CreatePrinter()
    {
        var printer = await _fixture.CreatePrinter();
        await Outbox.DispatchPendingAsync(CancellationToken.None);
        _handler.Clear();
        return printer;
    }

    [Fact]
    public async Task A_printer_that_starts_printing_gets_a_running_job_and_its_event_waits_in_the_outbox()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();

        await Report(printer.Id, UniversalPrinterState.Printing, "benchy.gcode");

        var job = Assert.Single(Jobs());
        Assert.Equal(printer.Id, job.PrinterId);
        Assert.Equal(_fixture.WorkspaceId, job.WorkspaceId);
        Assert.Equal("benchy.gcode", job.FileName);
        Assert.True(job.IsRunning);
        var message = Assert.Single(Outboxed());
        Assert.Equal("print-job.started", message.Type);
        Assert.Null(message.ProcessedAt);
        Assert.Equal(job.Id, Assert.IsType<PrintJobStarted>(message.ToEvent()).PrintJobId);
    }

    [Fact]
    public async Task A_finished_print_is_delivered_to_the_handlers_as_started_then_finished()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();

        await Report(printer.Id, UniversalPrinterState.Printing, "benchy.gcode");
        await Report(printer.Id, UniversalPrinterState.Completed, "benchy.gcode", minutes: 95);
        var drained = await Outbox.DispatchPendingAsync(CancellationToken.None);

        Assert.True(drained);
        Assert.Equal(PrintJobOutcome.Completed, Assert.Single(Jobs()).Outcome);
        Assert.Collection(_handler.Received,
            e => Assert.IsType<PrintJobStarted>(e),
            e => Assert.Equal(PrintJobOutcome.Completed, Assert.IsType<PrintJobFinished>(e).Outcome));
        Assert.All(Outboxed(), m => Assert.NotNull(m.ProcessedAt));
    }

    [Fact]
    public async Task A_finish_reported_while_the_job_is_saved_elsewhere_is_still_recorded()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(printer.Id, UniversalPrinterState.Printing, "benchy.gcode");
        var detailsRead = new BeforeFirstSave(
            context => context.ChangeTracker.Entries<PrintJob>().Any(e => e.State == EntityState.Modified),
            async () =>
            {
                await using var other = _fixture.NewContext();
                (await other.PrintJobs.SingleAsync()).RecordFileDetails(null);
                await other.SaveChangesAsync();
            });
        _meanwhile = detailsRead;

        await Report(printer.Id, UniversalPrinterState.Completed, "benchy.gcode", minutes: 5);
        await Report(printer.Id, UniversalPrinterState.Idle, minutes: 60);

        Assert.True(detailsRead.Ran);
        var job = Assert.Single(Jobs());
        Assert.Equal(PrintJobOutcome.Completed, job.Outcome);
        Assert.Equal(At.AddMinutes(5), job.EndedAt);
    }

    [Fact]
    public async Task A_start_that_replaces_the_jobs_own_while_it_is_saved_is_left_for_its_own_job()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await using (var context = _fixture.NewContext())
        {
            context.PrintStarts.Add(PrintStart.Record(
                _fixture.WorkspaceId, printer.Id, _fixture.UserId, "benchy.gcode", new PrintStartChoices(1, null), copy: null, At));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var newerStart = new BeforeFirstSave(
            context => context.ChangeTracker.Entries<PrintStart>().Any(e => e.State == EntityState.Deleted),
            async () =>
            {
                await using var other = _fixture.NewContext();
                (await other.PrintStarts.SingleAsync()).Replace(
                    _fixture.UserId, "benchy.gcode", new PrintStartChoices(2, null), copy: null, At.AddMinutes(1));
                await other.SaveChangesAsync();
            });
        _meanwhile = newerStart;

        await Report(printer.Id, UniversalPrinterState.Printing, "benchy.gcode");

        Assert.True(newerStart.Ran);
        Assert.False(Assert.Single(Jobs()).StartedByOctaGrid);
        await using var read = _fixture.NewContext();
        Assert.Equal(2, (await read.PrintStarts.SingleAsync(TestContext.Current.CancellationToken)).Plate);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_print_whose_report_is_tried_again_takes_its_start_unless_a_newer_one_replaced_it(bool replaced)
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(printer.Id, UniversalPrinterState.Printing, "cube.gcode");
        await using (var context = _fixture.NewContext())
        {
            context.PrintStarts.Add(PrintStart.Record(
                _fixture.WorkspaceId, printer.Id, _fixture.UserId, "benchy.gcode", new PrintStartChoices(1, null), copy: null, At.AddMinutes(5)));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // The conflict is on ending the running job, which is saved before the new job takes its start.
        var meanwhile = new BeforeFirstSave(
            context => context.ChangeTracker.Entries<PrintJob>().Any(e => e.State == EntityState.Modified),
            async () =>
            {
                await using var other = _fixture.NewContext();
                (await other.PrintJobs.SingleAsync()).RecordFileDetails(null);
                if (replaced)
                {
                    (await other.PrintStarts.SingleAsync()).Replace(
                        _fixture.UserId, "benchy.gcode", new PrintStartChoices(2, null), copy: null, At.AddMinutes(6));
                }

                await other.SaveChangesAsync();
            });
        _meanwhile = meanwhile;

        await Report(printer.Id, UniversalPrinterState.Printing, "benchy.gcode", minutes: 5);

        Assert.True(meanwhile.Ran);
        var job = Jobs().Single(j => j.FileName == "benchy.gcode");
        Assert.Equal(replaced ? null : 1, job.StartedPlate);
        await using var read = _fixture.NewContext();
        var left = await read.PrintStarts.SingleOrDefaultAsync(TestContext.Current.CancellationToken);
        Assert.Equal(replaced ? 2 : null, left?.Plate);
    }

    [Fact]
    public async Task Deleting_a_printer_keeps_its_jobs_and_ends_the_one_it_was_printing()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(printer.Id, UniversalPrinterState.Printing, "benchy.gcode");
        await Report(printer.Id, UniversalPrinterState.Completed, "benchy.gcode", minutes: 95);
        await Report(printer.Id, UniversalPrinterState.Printing, "cube.gcode", minutes: 100);
        var deletedAt = At.AddMinutes(130);

        await using (var context = _fixture.NewContext())
        {
            await _fixture.Printers(context, new FixedClock(deletedAt)).Delete(_fixture.UserId, printer.Id, CancellationToken.None);
        }

        var jobs = Jobs().OrderBy(j => j.StartedAt).ToList();
        Assert.Collection(jobs,
            j =>
            {
                Assert.Equal("benchy.gcode", j.FileName);
                Assert.Equal(PrintJobOutcome.Completed, j.Outcome);
            },
            j =>
            {
                Assert.Equal("cube.gcode", j.FileName);
                Assert.Equal(PrintJobOutcome.Unknown, j.Outcome);
                Assert.Equal(deletedAt, j.EndedAt);
            });
        Assert.All(jobs, j =>
        {
            Assert.Null(j.PrinterId);
            Assert.Equal(printer.Name, j.PrinterName);
        });
        var finished = Assert.IsType<PrintJobFinished>(Outboxed()[^1].ToEvent());
        Assert.Equal(PrintJobOutcome.Unknown, finished.Outcome);
        Assert.Equal(printer.Id, finished.PrinterId);
    }

    [Fact]
    public async Task What_the_printer_reported_about_the_print_is_kept_with_the_job()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(new PrinterStateChanged(printer.Id, UniversalPrinterState.Preparing, UniversalPrinterState.Printing, "benchy.gcode", At));

        await Report(new PrinterStateChanged(printer.Id, UniversalPrinterState.Printing, UniversalPrinterState.Failed, "benchy.gcode", At.AddMinutes(95))
        {
            Print = new PrintSummary
            {
                PrintDuration = TimeSpan.FromMinutes(88),
                Progress = 0.62,
                CurrentLayer = 74,
                LayersCount = 120,
                FilamentUsedMm = 2610,
                FailureMessage = "Heater extruder not heating at expected rate",
            },
        });

        var job = Assert.Single(Jobs());
        Assert.Equal(PrintJobOutcome.Failed, job.Outcome);
        Assert.True(job.StartObserved);
        Assert.True(job.EndObserved);
        Assert.Equal(TimeSpan.FromMinutes(88), job.PrintDuration);
        Assert.Equal(0.62, job.Progress);
        Assert.Equal(74, job.CurrentLayer);
        Assert.Equal(120, job.LayersCount);
        Assert.Equal(2610, job.FilamentUsedMm);
        Assert.Equal("Heater extruder not heating at expected rate", job.FailureMessage);
    }

    [Fact]
    public async Task A_print_already_running_when_the_agent_starts_is_recorded_from_when_the_printer_says_it_started()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();

        await Report(new PrinterStateChanged(printer.Id, null, UniversalPrinterState.Printing, "benchy.gcode", At.AddMinutes(60))
        {
            Print = new PrintSummary { TotalDuration = TimeSpan.FromMinutes(45) },
        });
        // The agent restarts and sees the same print again.
        await Report(new PrinterStateChanged(printer.Id, null, UniversalPrinterState.Printing, "benchy.gcode", At.AddMinutes(70))
        {
            Print = new PrintSummary { TotalDuration = TimeSpan.FromMinutes(55) },
        });

        var job = Assert.Single(Jobs());
        Assert.False(job.StartObserved);
        Assert.Equal(At.AddMinutes(15), job.StartedAt);
        Assert.True(job.IsRunning);
    }

    [Fact]
    public async Task A_print_that_ended_while_the_agent_was_away_is_recorded_once()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(new PrinterStateChanged(printer.Id, UniversalPrinterState.Preparing, UniversalPrinterState.Printing, "a.gcode", At));

        // The agent comes back, twice, to find another file finished.
        for (var restart = 0; restart < 2; restart++)
        {
            await Report(new PrinterStateChanged(printer.Id, null, UniversalPrinterState.Completed, "b.gcode", At.AddMinutes(300 + restart))
            {
                Print = new PrintSummary { TotalDuration = TimeSpan.FromMinutes(30) },
            });
        }

        var jobs = Jobs().OrderBy(j => j.StartedAt).ToList();
        Assert.Collection(jobs,
            j =>
            {
                Assert.Equal("a.gcode", j.FileName);
                Assert.Equal(PrintJobOutcome.Unknown, j.Outcome);
            },
            j =>
            {
                Assert.Equal("b.gcode", j.FileName);
                Assert.Equal(PrintJobOutcome.Completed, j.Outcome);
            });
    }

    [Fact]
    public async Task A_print_whose_end_was_lost_with_the_connection_ends_as_reported_when_the_agent_connects_again()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(new PrinterStateChanged(printer.Id, UniversalPrinterState.Preparing, UniversalPrinterState.Printing, "a.gcode", At));

        // The agent sends its last changes on each connection.
        for (var connection = 0; connection < 2; connection++)
        {
            await Report(printer.Id, UniversalPrinterState.Completed, "a.gcode", minutes: 95);
            await Report(printer.Id, UniversalPrinterState.Preparing, "a.gcode", minutes: 100);
        }

        await Report(new PrinterStateChanged(
            printer.Id, UniversalPrinterState.Preparing, UniversalPrinterState.Printing, "a.gcode", At.AddMinutes(105)));

        Assert.Collection(Jobs().OrderBy(j => j.StartedAt),
            j =>
            {
                Assert.Equal(PrintJobOutcome.Completed, j.Outcome);
                Assert.Equal(At.AddMinutes(95), j.EndedAt);
                Assert.False(j.EndObserved);
            },
            j =>
            {
                Assert.Equal(At.AddMinutes(105), j.StartedAt);
                Assert.True(j.IsRunning);
            });
        Assert.Equal(["print-job.started", "print-job.finished", "print-job.started"], Outboxed().Select(m => m.Type));
    }

    // Another agent ran the printer meanwhile but could not reach it, so it knows nothing about the print.
    [Theory]
    [InlineData(UniversalPrinterState.Offline)]
    [InlineData(UniversalPrinterState.Connecting)]
    [InlineData(UniversalPrinterState.Preparing)]
    public async Task An_end_sent_again_after_a_newer_state_that_says_nothing_about_the_print_ends_its_job(UniversalPrinterState newer)
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(new PrinterStateChanged(printer.Id, UniversalPrinterState.Preparing, UniversalPrinterState.Printing, "a.gcode", At));
        await Report(printer.Id, newer, minutes: 70);

        await Report(printer.Id, UniversalPrinterState.Completed, "a.gcode", minutes: 60);

        var job = Assert.Single(Jobs());
        Assert.Equal(PrintJobOutcome.Completed, job.Outcome);
        Assert.Equal(At.AddMinutes(60), job.EndedAt);
    }

    [Fact]
    public async Task A_pause_sent_again_after_the_print_was_seen_to_go_on_does_not_pause_it_again()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(new PrinterStateChanged(printer.Id, UniversalPrinterState.Preparing, UniversalPrinterState.Printing, "a.gcode", At));
        await Report(new PrinterStateChanged(
            printer.Id, UniversalPrinterState.Printing, UniversalPrinterState.Paused, "a.gcode", At.AddMinutes(10)));
        await Report(printer.Id, UniversalPrinterState.Printing, "a.gcode", minutes: 25);
        await Report(printer.Id, UniversalPrinterState.Offline, minutes: 40);

        await Report(printer.Id, UniversalPrinterState.Paused, "a.gcode", minutes: 10);

        var job = Assert.Single(Jobs());
        Assert.Null(job.PausedSince);
        Assert.Equal(TimeSpan.FromMinutes(15), job.PausedFor);
    }

    [Fact]
    public async Task A_start_sent_again_after_a_newer_offline_state_starts_the_job_that_is_missing()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(printer.Id, UniversalPrinterState.Offline, minutes: 70);

        await Report(printer.Id, UniversalPrinterState.Printing, "a.gcode", minutes: 60);

        var job = Assert.Single(Jobs());
        Assert.True(job.IsRunning);
        Assert.Equal(At.AddMinutes(60), job.StartedAt);
    }

    // The printer moved to another agent and back while its first agent was not connected, so that agent still has what it
    // saw before the move.
    [Theory]
    [InlineData(UniversalPrinterState.Completed, true, false)]
    [InlineData(UniversalPrinterState.Completed, true, true)]
    [InlineData(UniversalPrinterState.Printing, true, false)]
    [InlineData(UniversalPrinterState.Printing, true, true)]
    [InlineData(UniversalPrinterState.Printing, false, false)]
    [InlineData(UniversalPrinterState.Printing, false, true)]
    public async Task A_change_sent_again_from_before_the_last_known_print_changes_no_job(
        UniversalPrinterState old, bool isRunning, bool isOffline)
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(new PrinterStateChanged(
            printer.Id, UniversalPrinterState.Preparing, UniversalPrinterState.Printing, "a.gcode", At.AddMinutes(60)));
        if (!isRunning)
        {
            await Report(new PrinterStateChanged(
                printer.Id, UniversalPrinterState.Printing, UniversalPrinterState.Completed, "a.gcode", At.AddMinutes(90)));
        }

        if (isOffline)
        {
            await Report(printer.Id, UniversalPrinterState.Offline, "a.gcode", minutes: 95);
        }

        await Report(printer.Id, old, "a.gcode", minutes: 10);

        var job = Assert.Single(Jobs());
        Assert.Equal(isRunning, job.IsRunning);
        Assert.Equal(At.AddMinutes(60), job.StartedAt);
    }

    [Theory]
    [InlineData("b.gcode", null)]
    [InlineData("a.gcode", 20)]
    public async Task Another_print_replacing_the_running_one_ends_it_and_starts_a_new_job(string fileName, int? elapsedMinutes)
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(new PrinterStateChanged(printer.Id, UniversalPrinterState.Preparing, UniversalPrinterState.Printing, "a.gcode", At));

        // Another file, or the same file found started again after the agent was away.
        await Report(new PrinterStateChanged(
            printer.Id, elapsedMinutes is null ? UniversalPrinterState.Printing : null, UniversalPrinterState.Printing, fileName, At.AddMinutes(300))
        {
            Print = elapsedMinutes is { } minutes ? new PrintSummary { TotalDuration = TimeSpan.FromMinutes(minutes) } : null,
        });
        await Report(printer.Id, UniversalPrinterState.Offline, fileName, minutes: 301);

        var jobs = Jobs().OrderBy(j => j.StartedAt).ToList();
        Assert.Collection(jobs,
            j => Assert.Equal(PrintJobOutcome.Unknown, j.Outcome),
            j =>
            {
                Assert.Equal(fileName, j.FileName);
                Assert.True(j.IsRunning);
            });
        await using var context = _fixture.NewContext();
        var status = (await context.Printers.SingleAsync(p => p.Id == printer.Id, TestContext.Current.CancellationToken)).Status!;
        Assert.Equal(UniversalPrinterState.Offline, status.State);
    }

    [Fact]
    public async Task A_printer_cannot_have_two_running_jobs()
    {
        var printer = await CreatePrinter();
        await using var context = _fixture.NewContext();
        context.PrintJobs.Add(PrintJob.Start(_fixture.WorkspaceId, printer.Id, printer.Name, "benchy.gcode", At));
        context.PrintJobs.Add(PrintJob.Start(_fixture.WorkspaceId, printer.Id, printer.Name, "benchy.gcode", At));

        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Delivered_events_are_not_delivered_again()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(printer.Id, UniversalPrinterState.Printing);
        await Outbox.DispatchPendingAsync(CancellationToken.None);

        await Outbox.DispatchPendingAsync(CancellationToken.None);

        Assert.Single(_handler.Received);
    }

    [Fact]
    public async Task A_state_reported_by_an_agent_that_does_not_run_the_printer_is_ignored()
    {
        var printer = await CreatePrinter();
        var foreignAgent = _fixture.AddForeignAgent();
        using var listening = Recorder.Start();

        await Report(printer.Id, UniversalPrinterState.Printing, agentId: foreignAgent);

        Assert.Empty(Jobs());
        Assert.Empty(Outboxed());
    }

    [Fact]
    public async Task A_state_that_changes_no_job_starts_none_and_raises_no_event()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();

        await Report(printer.Id, UniversalPrinterState.Idle);
        await Report(printer.Id, UniversalPrinterState.Offline);

        Assert.Empty(Jobs());
        Assert.Empty(Outboxed());
    }

    [Fact]
    public async Task The_last_reported_state_is_kept_and_returned_with_the_printer_without_changing_its_version()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();

        await Report(printer.Id, UniversalPrinterState.Printing, minutes: 1);
        await Report(printer.Id, UniversalPrinterState.Offline, minutes: 2);

        await using var context = _fixture.NewContext();
        var read = await _fixture.Printers(context).GetPrinter(_fixture.UserId, _fixture.WorkspaceId, printer.Id, CancellationToken.None);
        Assert.Equal(UniversalPrinterState.Offline, read.State);
        Assert.Equal(printer.Version, read.Version);
        var status = (await context.Printers.SingleAsync(p => p.Id == printer.Id, TestContext.Current.CancellationToken)).Status!;
        Assert.Equal(At.AddMinutes(2), status.ObservedAt);
        Assert.Equal(At.AddMinutes(1), status.LastSeenAt);
    }

    [Fact]
    public async Task A_report_older_than_the_kept_state_does_not_replace_it()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();

        await Report(printer.Id, UniversalPrinterState.Idle, minutes: 5);
        await Report(printer.Id, UniversalPrinterState.Offline, minutes: 1);

        await using var context = _fixture.NewContext();
        var read = await _fixture.Printers(context).GetPrinter(_fixture.UserId, _fixture.WorkspaceId, printer.Id, CancellationToken.None);
        Assert.Equal(UniversalPrinterState.Idle, read.State);
    }

    [Fact]
    public async Task A_printer_no_agent_has_reported_on_has_no_state()
    {
        var printer = await CreatePrinter();

        Assert.Null(printer.State);
    }

    [Fact]
    public async Task A_failed_delivery_keeps_the_event_and_those_after_it_for_the_next_try_in_order()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(printer.Id, UniversalPrinterState.Printing);
        await Report(printer.Id, UniversalPrinterState.Cancelled, minutes: 3);
        _handler.FailNext = 1;

        var drained = await Outbox.DispatchPendingAsync(CancellationToken.None);

        Assert.False(drained);
        Assert.Empty(_handler.Received);
        var failed = Outboxed()[0];
        Assert.Equal(1, failed.Attempts);
        Assert.Contains("Handler failed", failed.LastError);
        Assert.All(Outboxed(), m => Assert.Null(m.ProcessedAt));

        Assert.True(await Outbox.DispatchPendingAsync(CancellationToken.None));
        Assert.Collection(_handler.Received, e => Assert.IsType<PrintJobStarted>(e), e => Assert.IsType<PrintJobFinished>(e));
    }

    [Fact]
    public async Task An_event_that_keeps_failing_is_left_behind_so_the_ones_after_it_go_out()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(printer.Id, UniversalPrinterState.Printing);
        await Report(printer.Id, UniversalPrinterState.Completed, minutes: 3);
        _handler.FailNext = OutboxDispatcher.MaxAttempts;

        for (var attempt = 0; attempt < OutboxDispatcher.MaxAttempts; attempt++)
        {
            Assert.False(await Outbox.DispatchPendingAsync(CancellationToken.None));
        }

        Assert.True(await Outbox.DispatchPendingAsync(CancellationToken.None));

        Assert.IsType<PrintJobFinished>(Assert.Single(_handler.Received));
        var stuck = Outboxed()[0];
        Assert.Null(stuck.ProcessedAt);
        Assert.Equal(OutboxDispatcher.MaxAttempts, stuck.Attempts);
    }

    [Fact]
    public async Task The_running_dispatcher_delivers_what_waited_and_what_is_recorded_later()
    {
        var printer = await CreatePrinter();
        using var listening = Recorder.Start();
        await Report(printer.Id, UniversalPrinterState.Printing);
        using var stop = new CancellationTokenSource();
        var running = Outbox.RunAsync(stop.Token);

        await _handler.WaitForAsync(1);
        // Recording signals the dispatcher.
        await Report(printer.Id, UniversalPrinterState.Completed, minutes: 3);
        await _handler.WaitForAsync(2);

        await stop.CancelAsync();
        await running;
        Assert.Collection(_handler.Received, e => Assert.IsType<PrintJobStarted>(e), e => Assert.IsType<PrintJobFinished>(e));
    }

    /// <summary>Keeps what it gets and can be told to fail, as a handler whose own store is down.</summary>
    private sealed class RecordingHandler : IDomainEventHandler
    {
        private readonly List<DomainEvent> _received = [];
        private readonly List<(int Count, TaskCompletionSource Done)> _waiters = [];

        public int FailNext { get; set; }

        public void Clear()
        {
            lock (_received)
            {
                _received.Clear();
            }
        }

        public IReadOnlyList<DomainEvent> Received
        {
            get
            {
                lock (_received)
                {
                    return _received.ToList();
                }
            }
        }

        public Task HandleAsync(DomainEvent domainEvent, CancellationToken cancellationToken)
        {
            lock (_received)
            {
                if (FailNext > 0)
                {
                    FailNext--;
                    throw new InvalidOperationException("Handler failed");
                }

                _received.Add(domainEvent);
                foreach (var (Count, Done) in _waiters.Where(w => _received.Count >= w.Count))
                {
                    Done.TrySetResult();
                }
            }

            return Task.CompletedTask;
        }

        public Task WaitForAsync(int count)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_received)
            {
                if (_received.Count >= count)
                {
                    return Task.CompletedTask;
                }

                _waiters.Add((count, done));
            }

            // Only a guard against a hang: the handler completes the wait as soon as the event arrives.
            return done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedClock(DateTimeOffset now)
        {
            _now = now;
        }

        public override DateTimeOffset GetUtcNow() => _now;
    }

    /// <summary>Reads the connectors the moment clients are told, as a client that answers at once.</summary>
    private sealed class ConnectorPublisher : IMessagePublisher
    {
        private readonly AgentConnectors _connectors;

        public ConnectorPublisher(AgentConnectors connectors)
        {
            _connectors = connectors;
        }

        public List<(Guid AgentId, Task<IReadOnlyList<ConnectorDescriptor>> Read)> Told { get; } = [];

        public void Publish(EntityChanged entity)
        {
        }

        public void Publish(AgentConnectorsChanged changed) =>
            Told.Add((changed.AgentId, _connectors.GetAsync(changed.AgentId, CancellationToken.None)));
    }
}
