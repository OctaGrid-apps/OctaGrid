using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Application.Agents;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Services;
using OctaGrid.Data.Events;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.PrintHistory;
using OctaGrid.Testing;
using SkiaSharp;

namespace OctaGrid.Application.Tests;

/// <summary>
/// A print job's picture is captured from its agent once the start is saved, kept scaled down as WebP, shared by jobs
/// whose source picture had the same bytes, and loaded by the history on demand.
/// </summary>
public sealed class PrintPicturesTests : IDisposable
{
    private const string File = "part.gcode";

    private readonly AgentLinkFixture _fixture = new();
    private readonly TempPictureFolder _pictures = new();
    private readonly ManualTimeProvider _time = new();

    public void Dispose()
    {
        _pictures.Dispose();
        _fixture.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_started_job_shows_its_picture_scaled_down_as_webp()
    {
        _fixture.Link.Thumbnails[File] = new PrintThumbnail("image/png", TempPictureFolder.Png(512, 512));
        var job = await StartJob();

        await Capture(job, Retries());

        var pictureId = Assert.Single((await History()).Jobs).PictureId;
        var picture = await Picture(Assert.NotNull(pictureId));
        Assert.Equal("image/webp", picture.ContentType);
        using var image = SKBitmap.Decode(picture.Data);
        Assert.Equal((256, 256), (image.Width, image.Height));
        Assert.Single(_pictures.Files());
    }

    [Fact]
    public async Task The_start_event_only_queues_the_capture_so_the_outbox_never_waits_for_the_printer()
    {
        _fixture.Link.Thumbnails[File] = new PrintThumbnail("image/png", TempPictureFolder.Png(512, 512));
        var job = await StartJob();
        var captures = Captures(Retries());

        await Started(job, captures);
        Assert.Empty(_fixture.Link.Sent);

        await captures.ProcessPendingAsync(Token);
        Assert.NotNull(Assert.Single((await History()).Jobs).PictureId);
    }

    [Fact]
    public async Task An_agent_that_never_answers_is_given_up_after_the_timeout_and_retried()
    {
        var hang = new TaskCompletionSource();
        _fixture.Link.ThumbnailsHang = hang.Task;
        var job = await StartJob();
        var retries = Retries();
        var captures = Captures(retries);
        await Started(job, captures);

        var capturing = captures.ProcessPendingAsync(Token);
        // The wait's timer is set once the request is out; the clock moves until it has fired.
        for (var i = 0; i < 1000 && !capturing.IsCompleted; i++)
        {
            _time.Advance(PrintPictures.AgentTimeout);
            await Task.Yield();
        }

        Assert.True(capturing.IsCompleted);
        await capturing;
        Assert.Equal(1, retries.PendingCount);
        hang.SetResult();
    }

    [Fact]
    public async Task Jobs_whose_picture_has_the_same_bytes_share_one_stored_image()
    {
        _fixture.Link.Thumbnails[File] = new PrintThumbnail("image/png", TempPictureFolder.Png(512, 512));
        var first = await StartJob();
        var second = await StartJob();

        await Capture(first, Retries());
        await Capture(second, Retries());

        var ids = (await History()).Jobs.Select(j => j.PictureId).Distinct().ToList();
        Assert.NotNull(Assert.Single(ids));
        Assert.Single(_pictures.Files());
    }

    [Fact]
    public async Task Another_picture_is_stored_apart()
    {
        var first = await StartJob();
        var second = await StartJob("other.gcode");
        _fixture.Link.Thumbnails[File] = new PrintThumbnail("image/png", TempPictureFolder.Png(512, 512, red: 10));
        _fixture.Link.Thumbnails["other.gcode"] = new PrintThumbnail("image/png", TempPictureFolder.Png(512, 512, red: 250));

        await Capture(first, Retries());
        await Capture(second, Retries());

        Assert.Equal(2, (await History()).Jobs.Select(j => j.PictureId).Distinct().Count());
        Assert.Equal(2, _pictures.Files().Count);
    }

    public static TheoryData<byte[]> Unreadable =>
    [
        "not an image"u8.ToArray(),
        TempPictureFolder.Png(PrintPictureEncoder.MaxSourceSide + 1, 8),
    ];

    [Theory]
    [MemberData(nameof(Unreadable))]
    public async Task A_picture_that_cannot_be_read_is_not_stored_or_retried(byte[] source)
    {
        _fixture.Link.Thumbnails[File] = new PrintThumbnail("image/png", source);
        var job = await StartJob();
        var retries = Retries();

        await Capture(job, retries);

        Assert.Null(Assert.Single((await History()).Jobs).PictureId);
        Assert.Empty(_pictures.Files());
        Assert.Equal(0, retries.PendingCount);
    }

    [Fact]
    public async Task A_printer_without_a_picture_leaves_the_job_without_one()
    {
        var job = await StartJob();
        var retries = Retries();

        await Capture(job, retries);

        Assert.Null(Assert.Single((await History()).Jobs).PictureId);
        Assert.Equal(0, retries.PendingCount);
    }

    [Fact]
    public async Task A_capture_the_agent_missed_is_retried_while_the_job_runs()
    {
        _fixture.Link.Thumbnails[File] = new PrintThumbnail("image/png", TempPictureFolder.Png(512, 512));
        var job = await StartJob();
        var retries = Retries();
        _fixture.Link.Unreachable.Add(_fixture.AgentId);

        await Capture(job, retries);
        Assert.Equal(1, retries.PendingCount);

        _fixture.Link.Unreachable.Clear();
        Assert.Equal(0, await retries.RetryPendingAsync(Token));
        Assert.NotNull(Assert.Single((await History()).Jobs).PictureId);
    }

    [Fact]
    public async Task Retrying_stops_once_the_job_has_ended()
    {
        var job = await StartJob();
        var retries = Retries();
        _fixture.Link.Unreachable.Add(_fixture.AgentId);
        await Capture(job, retries);

        await using (var context = _fixture.NewContext())
        {
            var saved = await context.PrintJobs.SingleAsync(j => j.Id == job.Id, Token);
            saved.Finish(PrintJobOutcome.Completed, saved.StartedAt.AddHours(1));
            await context.SaveChangesAsync(Token);
        }

        Assert.Equal(0, await retries.RetryPendingAsync(Token));
        Assert.Null(Assert.Single((await History()).Jobs).PictureId);
    }

    [Fact]
    public async Task A_job_changed_while_its_picture_is_attached_gets_the_picture_and_keeps_the_change()
    {
        _fixture.Link.Thumbnails[File] = new PrintThumbnail("image/png", TempPictureFolder.Png(512, 512));
        var job = await StartJob();
        var endedAt = DateTimeOffset.UtcNow;
        var printerEnds = new BeforeFirstSave(
            context => context.ChangeTracker.Entries<PrintJob>().Any(e => e.State == EntityState.Modified),
            async () =>
            {
                await using var other = _fixture.NewContext();
                var running = await other.PrintJobs.SingleAsync(j => j.Id == job.Id, Token);
                running.Finish(PrintJobOutcome.Completed, endedAt);
                await other.SaveChangesAsync(Token);
            });
        await using var context = _fixture.NewContext(interceptor: printerEnds);

        await new PrintPictures(context, _fixture.Link, _pictures.Store).CaptureAsync(job.Id, Token);

        Assert.True(printerEnds.Ran);
        await using var check = _fixture.NewContext();
        var saved = await check.PrintJobs.AsNoTracking().SingleAsync(j => j.Id == job.Id, Token);
        Assert.NotNull(saved.PictureId);
        Assert.Equal(PrintJobOutcome.Completed, saved.Outcome);
    }

    [Fact]
    public async Task A_picture_attached_on_a_second_try_is_announced_once()
    {
        _fixture.Link.Thumbnails[File] = new PrintThumbnail("image/png", TempPictureFolder.Png(512, 512));
        var job = await StartJob();
        var conflict = new BeforeFirstSave(IsAttaching, () => SaveElsewhere(job.Id));
        await using var context = _fixture.NewContext(interceptor: conflict);

        await new PrintPictures(context, _fixture.Link, _pictures.Store).CaptureAsync(job.Id, Token);

        Assert.True(conflict.Ran);
        await using var check = _fixture.NewContext();
        var events = (await check.OutboxMessages.AsNoTracking().ToListAsync(Token)).Select(m => m.ToEvent());
        Assert.Single(events.OfType<PrintJobPictureChanged>());
    }

    [Fact]
    public async Task A_picture_that_cannot_be_saved_does_not_stop_the_retry_of_another_job()
    {
        _fixture.Link.Thumbnails[File] = new PrintThumbnail("image/png", TempPictureFolder.Png(512, 512, red: 10));
        _fixture.Link.Thumbnails["other.gcode"] = new PrintThumbnail("image/png", TempPictureFolder.Png(512, 512, red: 250));
        var refused = await StartJob();
        var other = await StartJob("other.gcode");
        await using (var context = _fixture.NewContext())
        {
            // As a full or busy database refuses the update; raw SQL only to stage that failure.
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER RefuseJob BEFORE UPDATE ON PrintJobs WHEN OLD.FileName = 'part.gcode' BEGIN SELECT RAISE(ABORT, 'database or disk is full'); END;", Token);
        }

        var retries = Retries();
        retries.Schedule(refused.Id);
        retries.Schedule(other.Id);

        Assert.Equal(1, await retries.RetryPendingAsync(Token));

        var jobs = (await History()).Jobs;
        Assert.Null(jobs.Single(j => j.Id == refused.Id).PictureId);
        Assert.NotNull(jobs.Single(j => j.Id == other.Id).PictureId);
    }

    [Fact]
    public async Task Two_captures_of_the_same_bytes_at_once_store_one_image_both_jobs_show()
    {
        _fixture.Link.Thumbnails[File] = new PrintThumbnail("image/png", TempPictureFolder.Png(512, 512));
        var first = await StartJob();
        var second = await StartJob();
        var otherCaptureFirst = new BeforeFirstSave(
            context => context.ChangeTracker.Entries<PrintPicture>().Any(e => e.State == EntityState.Added),
            async () =>
            {
                await using var other = _fixture.NewContext();
                await new PrintPictures(other, _fixture.Link, _pictures.Store).CaptureAsync(second.Id, Token);
            });
        await using var context = _fixture.NewContext(interceptor: otherCaptureFirst);

        await new PrintPictures(context, _fixture.Link, _pictures.Store).CaptureAsync(first.Id, Token);

        Assert.True(otherCaptureFirst.Ran);
        var ids = (await History()).Jobs.Select(j => j.PictureId).Distinct().ToList();
        Assert.NotNull(Assert.Single(ids));
        Assert.Single(_pictures.Files());
        await using var check = _fixture.NewContext();
        Assert.Equal(1, await check.PrintPictures.CountAsync(Token));
    }

    [Fact]
    public async Task A_save_that_fails_for_another_reason_than_a_concurrent_capture_keeps_its_cause_and_no_image()
    {
        _fixture.Link.Thumbnails[File] = new PrintThumbnail("image/png", TempPictureFolder.Png(512, 512));
        var job = await StartJob();
        await using var context = _fixture.NewContext();
        // As a full or busy database refuses the insert; raw SQL only to stage that failure.
        await context.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER RefusePictures BEFORE INSERT ON PrintPictures BEGIN SELECT RAISE(ABORT, 'database or disk is full'); END;", Token);

        var thrown = await Assert.ThrowsAsync<DbUpdateException>(
            () => new PrintPictures(context, _fixture.Link, _pictures.Store).CaptureAsync(job.Id, Token));

        Assert.Contains("database or disk is full", thrown.InnerException?.Message);
        Assert.Empty(_pictures.Files());
    }

    [Theory]
    [InlineData(512, 512, 256, 256)]
    [InlineData(400, 300, 256, 192)]
    [InlineData(32, 32, 32, 32)]
    public void Encode_scales_down_to_the_longest_side_and_keeps_transparency(int width, int height, int expectedWidth, int expectedHeight)
    {
        var encoded = PrintPictureEncoder.Encode(TempPictureFolder.Png(width, height));

        Assert.NotNull(encoded);
        using var image = SKBitmap.Decode(encoded.Data);
        Assert.Equal((expectedWidth, expectedHeight), (encoded.Width, encoded.Height));
        Assert.Equal((expectedWidth, expectedHeight), (image.Width, image.Height));
        Assert.InRange(image.GetPixel(0, 0).Alpha, 100, 160);
    }

    [Fact]
    public async Task GetPicture_of_an_unknown_picture_is_not_found()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => Picture(Guid.NewGuid()));
    }

    private static bool IsAttaching(DbContext context) =>
        context.ChangeTracker.Entries<PrintJob>().Any(e => e.State == EntityState.Modified);

    // Another writer that saves the job, so a save that read it before conflicts.
    private async Task SaveElsewhere(Guid jobId)
    {
        await using var other = _fixture.NewContext();
        var job = await other.PrintJobs.SingleAsync(j => j.Id == jobId, Token);
        other.Entry(job).State = EntityState.Modified;
        await other.SaveChangesAsync(Token);
    }

    private async Task<PrintJob> StartJob(string fileName = File)
    {
        var printer = await _fixture.CreatePrinter();
        var job = PrintJob.Start(_fixture.WorkspaceId, printer.Id, "Printer", fileName, DateTimeOffset.UtcNow);
        await using var context = _fixture.NewContext();
        context.PrintJobs.Add(job);
        await context.SaveChangesAsync(Token);
        return job;
    }

    // Started as the outbox does, then the queue is worked through as its loop would.
    private async Task Capture(PrintJob job, PrintPictureRetries retries)
    {
        var captures = Captures(retries);
        await Started(job, captures);
        await captures.ProcessPendingAsync(Token);
    }

    private static Task Started(PrintJob job, PrintPictureCaptures captures) =>
        new PrintPictureCapture(captures).HandleAsync(new PrintJobStarted(job.Id, job.WorkspaceId, job.PrinterId!.Value, job.FileName), Token);

    private PrintPictureCaptures Captures(PrintPictureRetries retries) => new(Scopes(), retries);

    private PrintPictureRetries Retries() => new(Scopes());

    private IServiceScopeFactory Scopes() =>
        new ServiceCollection()
            .AddScoped(_ => _fixture.NewContext())
            .AddSingleton<IAgentLink>(_fixture.Link)
            .AddSingleton<IPrintPictureStore>(_pictures.Store)
            .AddSingleton<TimeProvider>(_time)
            .AddScoped<PrintPictures>()
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();

    private async Task<PrintHistoryPage> History()
    {
        await using var context = _fixture.NewContext();
        return await Service(context).GetHistory(_fixture.UserId, _fixture.WorkspaceId, new GetPrintHistoryQuery(), Token);
    }

    private async Task<PrintThumbnail> Picture(Guid pictureId)
    {
        await using var context = _fixture.NewContext();
        return await Service(context).GetPicture(_fixture.UserId, pictureId, Token);
    }

    private PrintHistoryService Service(Data.OctaGridContext context)
    {
        var access = TestAccess.For(context);
        var printers = new PrinterCommandsService(access, new PrinterRouting(context, access), _fixture.Secrets(context), _fixture.Link, _fixture.Connectors, new PrintStartRecords(context));
        return new(context, access, _pictures.Store, printers);
    }
}
