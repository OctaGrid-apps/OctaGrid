using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Events;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Services;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.PrintHistory;
using OctaGrid.Testing;

namespace OctaGrid.Application.Tests;

/// <summary>
/// Deleting from the print history: ended jobs go, with the pictures no remaining job shows, whose images are deleted
/// once the removal is saved; a running job is never deleted, and jobs of another workspace are not touched.
/// </summary>
public sealed class PrintHistoryDeleteTests : IDisposable
{
    private readonly AgentLinkFixture _fixture = new();
    private readonly TempPictureFolder _pictures = new();
    private readonly ManualTimeProvider _time = new();

    public PrintHistoryDeleteTests()
    {
        _time.Advance(TimeSpan.FromDays(10));
    }

    public void Dispose()
    {
        _pictures.Dispose();
        _fixture.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Deleted_jobs_take_along_the_pictures_no_other_job_shows_and_their_images_go_after_the_save()
    {
        var onlyTheirs = await AddPicture(takenAgo: TimeSpan.FromDays(1));
        var shared = await AddPicture(takenAgo: TimeSpan.FromDays(1));
        var first = await AddJob(onlyTheirs);
        var second = await AddJob(shared);
        var kept = await AddJob(shared);

        await Delete(first, second);

        Assert.Equal([kept], await JobIds());
        Assert.Equal([shared.Id], await PictureIds());
        Assert.Equal(2, _pictures.Files().Count);
        await using (var context = _fixture.NewContext())
        {
            Assert.Equal(2, await context.OutboxMessages.CountAsync(m => m.Type == "print-job.deleted", Token));
        }

        await Deliver();
        Assert.Single(_pictures.Files());
    }

    [Fact]
    public async Task A_picture_taken_just_now_is_kept_for_the_job_about_to_show_it()
    {
        var picture = await AddPicture(takenAgo: TimeSpan.FromSeconds(5));
        var job = await AddJob(picture);

        await Delete(job);

        Assert.Empty(await JobIds());
        Assert.Equal([picture.Id], await PictureIds());
    }

    [Fact]
    public async Task A_picture_kept_for_a_capture_that_never_shows_it_is_removed_once_the_grace_has_passed()
    {
        var picture = await AddPicture(takenAgo: TimeSpan.FromSeconds(5));
        await Delete(await AddJob(picture));

        _time.Advance(PrintPictureExpiry.UnshownGrace);
        await new PrintPictureExpiry(new ServiceCollection()
            .AddScoped(_ => _fixture.NewContext())
            .AddSingleton<IPrintHistoryLimits>(new DefaultPrintHistoryLimits())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>(), _time).ExpireAsync(Token);

        Assert.Empty(await PictureIds());
    }

    [Fact]
    public async Task A_request_naming_a_running_job_deletes_nothing()
    {
        var ended = await AddJob(null);
        var running = await AddJob(null, running: true);

        await Assert.ThrowsAsync<ValidationException>(() => Delete(ended, running));

        Assert.Equal([ended, running], (await JobIds()).Order());
    }

    [Fact]
    public async Task Jobs_of_another_workspace_and_unknown_ids_are_passed_over()
    {
        var ours = await AddJob(null);
        var theirs = await AddForeignJob();

        await Delete(ours, theirs, Guid.NewGuid());

        Assert.Equal([theirs], await JobIds());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(DeletePrintJobsRequest.MaxJobs + 1)]
    public async Task A_request_with_no_jobs_or_too_many_is_refused(int count)
    {
        await using var context = _fixture.NewContext();

        await Assert.ThrowsAsync<ValidationException>(() => Service(context).DeleteJobs(
            _fixture.UserId, _fixture.WorkspaceId, new DeletePrintJobsRequest([.. Enumerable.Range(0, count).Select(_ => Guid.NewGuid())]), Token));
    }

    [Fact]
    public async Task Clearing_deletes_every_ended_job_and_its_pictures_and_keeps_running_ones()
    {
        var picture = await AddPicture(takenAgo: TimeSpan.FromDays(1));
        await AddJob(picture);
        await AddJob(null);
        var running = await AddJob(null, running: true);

        await using var context = _fixture.NewContext();
        var cleared = await Service(context).ClearHistory(_fixture.UserId, _fixture.WorkspaceId, Token);

        Assert.Equal(new PrintJobsDeleted(2, 1), cleared);
        Assert.Equal([running], await JobIds());
        Assert.Empty(await PictureIds());
    }

    private async Task Delete(params Guid[] jobIds)
    {
        await using var context = _fixture.NewContext();
        await Service(context).DeleteJobs(_fixture.UserId, _fixture.WorkspaceId, new DeletePrintJobsRequest(jobIds), Token);
    }

    private PrintHistoryService Service(Data.OctaGridContext context)
    {
        var access = TestAccess.For(context);
        var printers = new PrinterCommandsService(access, new PrinterRouting(context, access), _fixture.Secrets(context), _fixture.Link, _fixture.Connectors, new PrintStartRecords(context));
        return new PrintHistoryService(context, access, _pictures.Store, printers, _time);
    }

    private async Task<PrintPicture> AddPicture(TimeSpan takenAgo)
    {
        var picture = PrintPicture.Create(
            Guid.CreateVersion7(), _fixture.WorkspaceId, Convert.ToHexStringLower(SHA256.HashData(Guid.NewGuid().ToByteArray())),
            EncodedPicture.ContentType, 1, 1, 3, _time.GetUtcNow() - takenAgo);
        await _pictures.Store.SaveAsync(_fixture.WorkspaceId, picture.Id, new byte[] { 1, 2, 3 }, Token);
        await using var context = _fixture.NewContext();
        context.PrintPictures.Add(picture);
        await context.SaveChangesAsync(Token);
        return picture;
    }

    private async Task<Guid> AddJob(PrintPicture? picture, bool running = false)
    {
        var printer = await _fixture.CreatePrinter();
        var job = Started(_fixture.WorkspaceId, printer.Id, running);
        if (picture is not null)
        {
            job.ShowPicture(picture);
        }

        await using var context = _fixture.NewContext();
        context.PrintJobs.Add(job);
        await context.SaveChangesAsync(Token);
        return job.Id;
    }

    private async Task<Guid> AddForeignJob()
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        var owner = TestData.User(Guid.NewGuid(), "Someone else", $"{Guid.NewGuid():N}@example.com");
        var workspace = TestData.Workspace(Guid.NewGuid(), "Someone else's", owner.Id);
        var job = Started(workspace.Id, printer.Id, running: false);
        context.Users.Add(owner);
        context.Workspaces.Add(workspace);
        context.PrintJobs.Add(job);
        await context.SaveChangesAsync(Token);
        return job.Id;
    }

    private PrintJob Started(Guid workspaceId, Guid printerId, bool running)
    {
        var startedAt = _time.GetUtcNow().AddDays(-2);
        var job = PrintJob.Start(workspaceId, printerId, "Printer", "part.gcode", startedAt);
        if (!running)
        {
            job.Finish(PrintJobOutcome.Completed, startedAt.AddHours(1));
        }

        return job;
    }

    private async Task<List<Guid>> JobIds()
    {
        await using var context = _fixture.NewContext();
        return await context.PrintJobs.Select(j => j.Id).ToListAsync(Token);
    }

    private async Task<List<Guid>> PictureIds()
    {
        await using var context = _fixture.NewContext();
        return await context.PrintPictures.Select(p => p.Id).ToListAsync(Token);
    }

    // Delivers the saved events as the outbox does, with only the picture remover listening.
    private Task<bool> Deliver()
    {
        var store = new ServiceCollection().AddSingleton(_pictures.Store).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        return new OutboxDispatcher(new ServiceCollection()
            .AddScoped(_ => _fixture.NewContext())
            .AddScoped<IDomainEventHandler>(_ => new PrintPictureRemover(_pictures.Store, new PrintPictureRemovalRetries(store)))
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>()).DispatchPendingAsync(Token);
    }
}
