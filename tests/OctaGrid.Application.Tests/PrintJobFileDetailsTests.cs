using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Application.Agents;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Data.Events;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;

namespace OctaGrid.Application.Tests;

/// <summary>
/// A started job's file details are read off the outbox and recorded once; an agent that cannot be reached delays them
/// without losing them, and a printer without the file is not asked again.
/// </summary>
public sealed class PrintJobFileDetailsTests : IDisposable
{
    private const string File = "Benchy";

    private static readonly PrintJobDetails Benchy = new("Benchy.gcode.3mf", 2048, new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero))
    {
        EstimatedTimeSeconds = 3600,
        FilamentWeightGrams = 12.5,
        MaterialType = "PLA",
        Colors = ["FF0000"],
    };

    private readonly AgentLinkFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_started_jobs_details_are_read_off_the_outbox_and_recorded()
    {
        _fixture.Link.JobDetails[File] = Benchy;
        var job = await StartJob();
        var reads = Reads(Retries());

        await Started(job, reads);
        Assert.DoesNotContain(_fixture.Link.Sent, s => s.Request is GetPrintJobDetailsRequest);
        await reads.ProcessPendingAsync(Token);

        var saved = await Load(job);
        Assert.True(saved.FileDetailsRecorded);
        Assert.Equal(("Benchy.gcode.3mf", 2048L, "PLA"), (saved.PrinterFileName, saved.FileSize!.Value, saved.MaterialType));
        Assert.Equal((TimeSpan.FromHours(1), 12.5), (saved.PlannedDuration!.Value, saved.PlannedFilamentGrams!.Value));
        Assert.Equal(["FF0000"], saved.Colors);
        Assert.Equal(new GetPrintJobDetailsRequest(job.PrinterId!.Value, File, Plate: null), Assert.Single(DetailRequests()));
    }

    [Fact]
    public async Task An_agent_that_cannot_be_reached_delays_the_details_without_losing_them()
    {
        _fixture.Link.JobDetails[File] = Benchy;
        var job = await StartJob();
        var retries = Retries();
        var reads = Reads(retries);
        _fixture.Link.Unreachable.Add(_fixture.AgentId);

        await Started(job, reads);
        await reads.ProcessPendingAsync(Token);

        Assert.False((await Load(job)).FileDetailsRecorded);
        Assert.Equal(1, retries.PendingCount);

        _fixture.Link.Unreachable.Clear();
        Assert.Equal(0, await retries.RetryPendingAsync(Token));
        Assert.Equal("PLA", (await Load(job)).MaterialType);
    }

    [Fact]
    public async Task A_printer_without_the_file_is_recorded_as_asked_and_not_asked_again()
    {
        var job = await StartJob();

        await Record(job);
        await Record(job);

        var saved = await Load(job);
        Assert.True(saved.FileDetailsRecorded);
        Assert.Null(saved.MaterialType);
        Assert.Single(DetailRequests());
    }

    [Fact]
    public async Task Details_recorded_while_the_printer_reports_a_state_change_keep_both()
    {
        _fixture.Link.JobDetails[File] = Benchy;
        var job = await StartJob();
        var printerReports = new BeforeFirstSave(
            context => context.ChangeTracker.Entries<PrintJob>().Any(e => e.State == EntityState.Modified),
            async () =>
            {
                await using var other = _fixture.NewContext();
                var running = await other.PrintJobs.SingleAsync(j => j.Id == job.Id, Token);
                PrintJob.Follow(running, running.WorkspaceId, running.PrinterId!.Value, "Printer",
                    new PrinterObservation(UniversalPrinterState.Printing, DateTimeOffset.UtcNow) { Previous = UniversalPrinterState.Printing, FileName = File, Progress = 0.3 });
                await other.SaveChangesAsync(Token);
            });
        await using var context = _fixture.NewContext(interceptor: printerReports);

        await new PrintJobFileDetails(context, _fixture.Link).RecordAsync(job.Id, Token);

        Assert.True(printerReports.Ran);
        var saved = await Load(job);
        Assert.Equal("PLA", saved.MaterialType);
        Assert.Equal(0.3, saved.Progress);
        await using var check = _fixture.NewContext();
        Assert.Equal(1, await check.OutboxMessages.CountAsync(m => m.Type == "print-job.details-recorded", Token));
    }

    [Fact]
    public async Task A_job_whose_saves_keep_conflicting_does_not_hold_up_the_next_in_the_same_context()
    {
        _fixture.Link.JobDetails[File] = Benchy;
        var busy = await StartJob();
        var next = await StartJob();
        var progress = 0d;
        var printerReports = new OnEverySave(
            context => context.ChangeTracker.Entries<PrintJob>().Any(e => e.State == EntityState.Modified && e.Entity.Id == busy.Id),
            async () =>
            {
                await using var other = _fixture.NewContext();
                var running = await other.PrintJobs.SingleAsync(j => j.Id == busy.Id, Token);
                progress += 0.1;
                PrintJob.Follow(running, running.WorkspaceId, running.PrinterId!.Value, "Printer",
                    new PrinterObservation(UniversalPrinterState.Printing, DateTimeOffset.UtcNow) { Previous = UniversalPrinterState.Printing, FileName = File, Progress = progress });
                await other.SaveChangesAsync(Token);
            });
        await using var context = _fixture.NewContext(interceptor: printerReports);
        var details = new PrintJobFileDetails(context, _fixture.Link);

        await Assert.ThrowsAsync<ConflictException>(() => details.RecordAsync(busy.Id, Token));
        await details.RecordAsync(next.Id, Token);

        Assert.False((await Load(busy)).FileDetailsRecorded);
        Assert.True((await Load(next)).FileDetailsRecorded);
    }

    private async Task<PrintJob> StartJob()
    {
        var printer = await _fixture.CreatePrinter();
        var job = PrintJob.Start(_fixture.WorkspaceId, printer.Id, "Printer", File, DateTimeOffset.UtcNow);
        await using var context = _fixture.NewContext();
        context.PrintJobs.Add(job);
        await context.SaveChangesAsync(Token);
        return job;
    }

    private async Task Record(PrintJob job)
    {
        await using var context = _fixture.NewContext();
        await new PrintJobFileDetails(context, _fixture.Link).RecordAsync(job.Id, Token);
    }

    private async Task<PrintJob> Load(PrintJob job)
    {
        await using var context = _fixture.NewContext();
        return await context.PrintJobs.AsNoTracking().SingleAsync(j => j.Id == job.Id, Token);
    }

    private List<AgentRequest> DetailRequests() =>
        [.. _fixture.Link.Sent.Select(s => s.Request).Where(r => r is GetPrintJobDetailsRequest)];

    private static Task Started(PrintJob job, PrintJobFileDetailsReads reads) =>
        new PrintJobFileDetailsRead(reads).HandleAsync(new PrintJobStarted(job.Id, job.WorkspaceId, job.PrinterId!.Value, job.FileName), Token);

    private PrintJobFileDetailsReads Reads(PrintJobFileDetailsRetries retries) => new(Scopes(), retries);

    private PrintJobFileDetailsRetries Retries() => new(Scopes());

    private IServiceScopeFactory Scopes() =>
        new ServiceCollection()
            .AddScoped(_ => _fixture.NewContext())
            .AddSingleton<IAgentLink>(_fixture.Link)
            .AddScoped<PrintJobFileDetails>()
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();

    // Makes a change of its own before every save it matches, so each of those saves conflicts.
    private sealed class OnEverySave : SaveChangesInterceptor
    {
        private readonly Func<Task> _change;
        private readonly Func<DbContext, bool> _when;

        public OnEverySave(Func<DbContext, bool> when, Func<Task> change)
        {
            _when = when;
            _change = change;
        }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } context && _when(context))
            {
                await _change();
            }

            return result;
        }
    }
}
