using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Application.Events;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Data.Events;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Testing;

namespace OctaGrid.Application.Tests;

/// <summary>
/// A workspace's picture retention: older jobs stop showing their picture, pictures no job shows are removed and
/// their images deleted after the save; jobs are always kept, and unlimited retention removes only pictures no job
/// shows.
/// </summary>
public sealed class PrintPictureExpiryTests : IDisposable
{
    private const string File = "part.gcode";
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    // How far the tests' "now" is from where every ManualTimeProvider starts, so past saves can be staged with one.
    private const int DaysOfHistory = 500;

    private readonly AgentLinkFixture _fixture = new();
    private readonly TempPictureFolder _pictures = new();
    private readonly ManualTimeProvider _time = new();

    public PrintPictureExpiryTests()
    {
        _time.Advance(TimeSpan.FromDays(DaysOfHistory));
    }

    public void Dispose()
    {
        _pictures.Dispose();
        _fixture.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Older_jobs_lose_their_picture_and_images_no_job_shows_are_deleted_after_the_save()
    {
        var expired = await AddPicture(daysAgo: 40);
        var printedAgain = await AddPicture(daysAgo: 40);
        var oldJob = await AddJob(daysAgo: 40, expired);
        var oldJobOfTheSamePlate = await AddJob(daysAgo: 40, printedAgain);
        var newJob = await AddJob(daysAgo: 1, printedAgain);

        await Expiry(new FixedLimits(Retention)).ExpireAsync(Token);

        // Removed from the database first; the image goes when the event is delivered.
        Assert.Equal([printedAgain.Id], await PictureIds());
        Assert.Equal(2, _pictures.Files().Count);
        await Deliver(_pictures.Store);

        Assert.Equal([PictureFile(printedAgain)], _pictures.Files());
        var shown = await ShownPictures();
        Assert.Equal(3, shown.Count);
        Assert.Null(shown[oldJob.Id]);
        Assert.Null(shown[oldJobOfTheSamePlate.Id]);
        Assert.Equal(printedAgain.Id, shown[newJob.Id]);
    }

    [Fact]
    public async Task A_workspace_that_fails_does_not_stop_the_others_from_expiring()
    {
        // Sorts first, so it is met before the workspace that works.
        var deleted = Guid.Empty;
        await AddPicture(daysAgo: 40, workspaceId: deleted);
        await AddPicture(daysAgo: 40);

        await Expiry(new FixedLimits(Retention, failingFor: deleted)).ExpireAsync(Token);

        await using var context = _fixture.NewContext();
        Assert.Equal([deleted], await context.PrintPictures.Select(p => p.WorkspaceId).ToListAsync(Token));
    }

    [Fact]
    public async Task A_job_still_running_keeps_its_picture_and_its_state_changes_do_not_stop_the_others()
    {
        var picture = await AddPicture(daysAgo: 40);
        var stillRunning = await AddJob(daysAgo: 40, picture, running: true);
        var ended = await AddJob(daysAgo: 40, picture);
        var printerReports = new BeforeFirstSave(
            context => context.ChangeTracker.Entries<PrintJob>().Any(e => e.State == EntityState.Modified),
            () => ReportPrinting(stillRunning));

        await Expiry(new FixedLimits(Retention), printerReports).ExpireAsync(Token);

        var shown = await ShownPictures();
        Assert.Equal(picture.Id, shown[stillRunning.Id]);
        Assert.Null(shown[ended.Id]);
        Assert.Equal([picture.Id], await PictureIds());
    }

    [Fact]
    public async Task Unlimited_retention_keeps_every_shown_picture_and_removes_those_no_job_shows()
    {
        var picture = await AddPicture(daysAgo: 400);
        var job = await AddJob(daysAgo: 400, picture);
        await AddPicture(daysAgo: 400);

        await Expiry(new DefaultPrintHistoryLimits()).ExpireAsync(Token);
        await Deliver(_pictures.Store);

        Assert.Equal([picture.Id], await PictureIds());
        Assert.Equal([PictureFile(picture)], _pictures.Files());
        Assert.Equal(picture.Id, (await ShownPictures())[job.Id]);
    }

    [Fact]
    public async Task A_picture_no_job_shows_is_kept_while_a_job_took_it_lately()
    {
        // As a capture that saved its picture and has not shown it yet.
        var justCaptured = await AddPicture(daysAgo: 0);
        await AddPicture(daysAgo: 40);

        await Expiry(new FixedLimits(Retention)).ExpireAsync(Token);

        Assert.Equal([justCaptured.Id], await PictureIds());
    }

    [Fact]
    public async Task An_image_that_cannot_be_deleted_does_not_fail_the_event_and_is_tried_again()
    {
        var picture = await AddPicture(daysAgo: 40);
        await AddJob(daysAgo: 40, picture);
        await Expiry(new FixedLimits(Retention)).ExpireAsync(Token);
        var store = new UnavailablePictureStore(_pictures.Store) { Down = true };
        var retries = new PrintPictureRemovalRetries(StoreScopes(store));

        Assert.True(await Deliver(store, retries));

        Assert.Equal(1, retries.PendingCount);
        Assert.Single(_pictures.Files());
        store.Down = false;
        Assert.Equal(0, await retries.RetryPendingAsync(Token));
        Assert.Empty(_pictures.Files());
    }

    [Fact]
    public async Task A_picture_a_new_print_takes_while_it_expires_is_kept_for_that_print()
    {
        var plate = TempPictureFolder.Png(64, 64);
        _fixture.Link.Thumbnails[File] = new PrintThumbnail("image/png", plate);
        var picture = await AddPicture(daysAgo: 40, plate);
        await AddJob(daysAgo: 40, picture);
        var reprint = await AddJob(daysAgo: 0, picture: null, running: true);
        var captureMeanwhile = new BeforeFirstSave(
            context => context.ChangeTracker.Entries<PrintPicture>().Any(e => e.State == EntityState.Deleted),
            () => Capture(reprint));

        await Expiry(new FixedLimits(Retention), captureMeanwhile).ExpireAsync(Token);
        await Deliver(_pictures.Store);

        Assert.True(captureMeanwhile.Ran);
        Assert.Equal(picture.Id, (await ShownPictures())[reprint.Id]);
        Assert.Equal([picture.Id], await PictureIds());
        Assert.Equal([PictureFile(picture)], _pictures.Files());
    }

    [Fact]
    public async Task A_new_print_whose_found_picture_expires_before_it_is_taken_gets_a_new_one()
    {
        var plate = TempPictureFolder.Png(64, 64);
        _fixture.Link.Thumbnails[File] = new PrintThumbnail("image/png", plate);
        var picture = await AddPicture(daysAgo: 40, plate);
        await AddJob(daysAgo: 40, picture);
        var reprint = await AddJob(daysAgo: 0, picture: null, running: true);
        var expiryMeanwhile = new BeforeFirstSave(_ => true, () => Expiry(new FixedLimits(Retention)).ExpireAsync(Token));
        await using var context = _fixture.NewContext(interceptor: expiryMeanwhile);

        await new PrintPictures(context, _fixture.Link, _pictures.Store, _time).CaptureAsync(reprint.Id, Token);

        Assert.True(expiryMeanwhile.Ran);
        var shown = (await ShownPictures())[reprint.Id];
        Assert.NotNull(shown);
        Assert.NotEqual(picture.Id, shown);
        Assert.Equal([shown.Value], await PictureIds());
    }

    // As PrinterStateRecorder saves a running job on a state change.
    private async Task ReportPrinting(PrintJob job)
    {
        await using var context = _fixture.NewContext();
        var running = await context.PrintJobs.SingleAsync(j => j.Id == job.Id, Token);
        var observation = new PrinterObservation(UniversalPrinterState.Printing, _time.GetUtcNow())
        {
            Previous = UniversalPrinterState.Printing,
            FileName = File,
            PrintDuration = _time.GetUtcNow() - running.StartedAt,
        };
        PrintJob.Follow(running, running.WorkspaceId, running.PrinterId!.Value, "Printer", observation);
        await context.SaveChangesAsync(Token);
    }

    private async Task Capture(PrintJob job)
    {
        await using var context = _fixture.NewContext();
        await new PrintPictures(context, _fixture.Link, _pictures.Store, _time).CaptureAsync(job.Id, Token);
    }

    private async Task<PrintPicture> AddPicture(int daysAgo, byte[]? source = null, Guid? workspaceId = null)
    {
        var workspace = workspaceId ?? _fixture.WorkspaceId;
        var then = new ManualTimeProvider();
        then.Advance(TimeSpan.FromDays(DaysOfHistory - daysAgo));
        var picture = PrintPicture.Create(
            Guid.CreateVersion7(), workspace, Convert.ToHexStringLower(SHA256.HashData(source ?? Guid.NewGuid().ToByteArray())),
            EncodedPicture.ContentType, 1, 1, 3, then.GetUtcNow());
        await _pictures.Store.SaveAsync(workspace, picture.Id, new byte[] { 1, 2, 3 }, Token);
        await using var context = _fixture.NewContext(time: then);
        context.PrintPictures.Add(picture);
        await context.SaveChangesAsync(Token);
        return picture;
    }

    private async Task<PrintJob> AddJob(int daysAgo, PrintPicture? picture, bool running = false)
    {
        var printer = await _fixture.CreatePrinter();
        var startedAt = _time.GetUtcNow().AddDays(-daysAgo);
        var job = PrintJob.Start(_fixture.WorkspaceId, printer.Id, "Printer", File, startedAt);
        if (!running)
        {
            job.Finish(PrintJobOutcome.Completed, startedAt.AddHours(1));
        }

        if (picture is not null)
        {
            job.ShowPicture(picture);
        }

        await using var context = _fixture.NewContext();
        context.PrintJobs.Add(job);
        await context.SaveChangesAsync(Token);
        return job;
    }

    private string PictureFile(PrintPicture picture) =>
        Path.Combine(_pictures.Root, picture.WorkspaceId.ToString("N"), picture.Id.ToString("N"));

    private async Task<List<Guid>> PictureIds()
    {
        await using var context = _fixture.NewContext();
        return await context.PrintPictures.Select(p => p.Id).ToListAsync(Token);
    }

    private async Task<Dictionary<Guid, Guid?>> ShownPictures()
    {
        await using var context = _fixture.NewContext();
        return await context.PrintJobs.ToDictionaryAsync(j => j.Id, j => j.PictureId, Token);
    }

    private PrintPictureExpiry Expiry(IPrintHistoryLimits limits, BeforeFirstSave? interceptor = null) =>
        new(new ServiceCollection()
            .AddScoped(_ => _fixture.NewContext(interceptor: interceptor))
            .AddSingleton(limits)
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>(), _time);

    private Task<bool> Deliver(IPrintPictureStore store) => Deliver(store, new PrintPictureRemovalRetries(StoreScopes(store)));

    // Delivers the saved events as the outbox does, with only the picture remover listening.
    private Task<bool> Deliver(IPrintPictureStore store, PrintPictureRemovalRetries retries) =>
        new OutboxDispatcher(new ServiceCollection()
            .AddScoped(_ => _fixture.NewContext())
            .AddScoped<IDomainEventHandler>(_ => new PrintPictureRemover(store, retries))
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>()).DispatchPendingAsync(Token);

    private static IServiceScopeFactory StoreScopes(IPrintPictureStore store) =>
        new ServiceCollection().AddSingleton(store).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

    private sealed class FixedLimits : IPrintHistoryLimits
    {
        private readonly Guid? _failingFor;
        private readonly TimeSpan _retention;

        public FixedLimits(TimeSpan retention, Guid? failingFor = null)
        {
            _retention = retention;
            _failingFor = failingFor;
        }

        // As a host's limits fail for a workspace that was deleted while its pictures are still there.
        public Task<PrintHistoryLimits> ForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken) =>
            workspaceId == _failingFor
                ? throw new NotFoundException("Workspace not found.")
                : Task.FromResult(new PrintHistoryLimits(_retention));
    }

    private sealed class UnavailablePictureStore : IPrintPictureStore
    {
        private readonly IPrintPictureStore _inner;

        public UnavailablePictureStore(IPrintPictureStore inner)
        {
            _inner = inner;
        }

        public bool Down { get; set; }

        public Task SaveAsync(Guid workspaceId, Guid pictureId, ReadOnlyMemory<byte> image, CancellationToken cancellationToken) =>
            Down ? throw new StorageUnavailableException("Down.") : _inner.SaveAsync(workspaceId, pictureId, image, cancellationToken);

        public Task<byte[]> ReadAsync(Guid workspaceId, Guid pictureId, CancellationToken cancellationToken) =>
            _inner.ReadAsync(workspaceId, pictureId, cancellationToken);

        public Task DeleteAsync(Guid workspaceId, Guid pictureId, CancellationToken cancellationToken) =>
            Down ? throw new StorageUnavailableException("Down.") : _inner.DeleteAsync(workspaceId, pictureId, cancellationToken);
    }
}
