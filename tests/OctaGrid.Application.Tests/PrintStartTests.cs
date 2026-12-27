using Microsoft.EntityFrameworkCore;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Services;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Notifications;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Testing;

namespace OctaGrid.Application.Tests;

/// <summary>
/// A print OctaGrid started gives the job it began its plate, start options and library file; a print started at the
/// printer, of another file or long after, gets none, and one start goes to one job.
/// </summary>
public sealed class PrintStartTests : IDisposable
{
    private const string ConnectorId = "octagrid.bambu-mqtt";

    private static readonly PrintStartChoices Choices = new(Plate: 2, new Dictionary<string, string> { ["bed_leveling"] = "false" });

    private readonly AgentLinkFixture _fixture = new();
    private readonly TempLibraryFolder _folder = new();
    private readonly ManualTimeProvider _time = new();

    public void Dispose()
    {
        _fixture.Dispose();
        _folder.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Benchy.gcode.3mf", "Benchy", 1, true)]
    [InlineData("a.gcode", "a.gcode", 29, true)]
    [InlineData("a.gcode", "a.gcode", -1, true)]
    [InlineData("a.gcode", "b.gcode", 1, false)]
    [InlineData("a.gcode", "a.gcode", 31, false)]
    [InlineData("a.gcode", "a.gcode", -5, false)]
    public async Task The_next_job_of_the_started_file_within_the_window_takes_the_start(
        string fileName, string jobName, int minutesLater, bool takes)
    {
        var printer = await Printer();
        await Start(printer, fileName, Choices);

        var job = await Report(printer, jobName, minutesLater);

        Assert.Equal(takes, job.StartedByOctaGrid);
        Assert.Equal(takes ? 2 : null, job.StartedPlate);
        Assert.Equal(takes ? Choices.Options : new Dictionary<string, string>(), job.StartOptions);
        Assert.Equal(takes ? _fixture.UserId : null, job.StartedByUserId);
    }

    [Fact]
    public async Task One_start_goes_to_one_job()
    {
        var printer = await Printer();
        await Start(printer, "a.gcode", Choices);

        var first = await Report(printer, "a.gcode", 1);
        await Report(printer, "a.gcode", 10, UniversalPrinterState.Completed);
        var second = await Report(printer, "a.gcode", 11);

        Assert.True(first.StartedByOctaGrid);
        Assert.NotEqual(first.Id, second.Id);
        Assert.False(second.StartedByOctaGrid);
    }

    [Fact]
    public async Task A_start_that_could_not_be_sent_gives_a_later_print_at_the_printer_nothing()
    {
        var printer = await Printer();
        _fixture.Link.Unreachable.Add(_fixture.AgentId);
        await Assert.ThrowsAsync<AgentUnavailableException>(() => Start(printer, "a.gcode", Choices));
        _fixture.Link.Unreachable.Clear();

        var job = await Report(printer, "a.gcode", 1);

        Assert.False(job.StartedByOctaGrid);
    }

    [Fact]
    public async Task A_file_sent_from_the_library_and_started_records_the_library_file_until_it_is_deleted_from_the_printer()
    {
        var printer = await Printer();
        var file = await SendFromLibrary(printer, "part.gcode");

        await Start(printer, "part.gcode", choices: null);
        var fromLibrary = await Report(printer, "part.gcode", 1);
        await Report(printer, "part.gcode", 2, UniversalPrinterState.Completed);
        await using (var context = _fixture.NewContext())
        {
            await Commands(context).DeleteFile(_fixture.UserId, printer, "part.gcode", Token);
        }

        await Start(printer, "part.gcode", choices: null);
        var afterDelete = await Report(printer, "part.gcode", 3);

        Assert.Equal((file.Id, file.Sha256), (fromLibrary.LibraryFileId, fromLibrary.LibraryFileSha256));
        Assert.True(afterDelete.StartedByOctaGrid);
        Assert.Null(afterDelete.LibraryFileId);
    }

    [Fact]
    public async Task The_details_are_asked_for_the_started_plate_and_a_printer_file_of_another_size_is_not_the_library_file()
    {
        var printer = await Printer();
        var file = await SendFromLibrary(printer, "part.gcode");
        await Start(printer, "part.gcode", Choices);
        var job = await Report(printer, "part", 1);
        _fixture.Link.JobDetails["part"] = new PrintJobDetails("part.gcode", file.SizeBytes + 1, null);

        await using (var context = _fixture.NewContext())
        {
            await new PrintJobFileDetails(context, _fixture.Link).RecordAsync(job.Id, Token);
        }

        var request = Assert.Single(_fixture.Link.Sent.Select(s => s.Request).OfType<GetPrintJobDetailsRequest>());
        Assert.Equal(2, request.Plate);
        var saved = await Load(job.Id);
        Assert.Null(saved.LibraryFileId);
        Assert.Null(saved.LibraryFileSha256);
    }

    [Fact]
    public async Task A_start_whose_reply_was_cancelled_after_sending_is_kept_for_the_job()
    {
        var printer = await Printer();
        _fixture.Link.CancelledAfterSending = typeof(StartPrintRequest);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Start(printer, "a.gcode", Choices));
        _fixture.Link.CancelledAfterSending = null;

        var job = await Report(printer, "a.gcode", 1);

        Assert.True(job.StartedByOctaGrid);
    }

    [Fact]
    public async Task A_start_the_printer_did_not_confirm_is_kept_for_the_job()
    {
        var printer = await Printer();
        var file = await SendFromLibrary(printer, "part.gcode");
        _fixture.Link.Unconfirmed = typeof(StartPrintRequest);
        await Assert.ThrowsAsync<UnconfirmedCommandException>(() => Start(printer, "part.gcode", Choices));

        var job = await Report(printer, "part.gcode", 1);

        Assert.True(job.StartedByOctaGrid);
        Assert.Equal((_fixture.UserId, 2, file.Id), (job.StartedByUserId, job.StartedPlate, job.LibraryFileId));
    }

    [Fact]
    public async Task A_start_the_agent_refused_gives_a_later_print_at_the_printer_nothing()
    {
        var printer = await Printer();
        _fixture.Link.Refused = typeof(StartPrintRequest);
        await Assert.ThrowsAsync<ValidationException>(() => Start(printer, "a.gcode", Choices));

        var job = await Report(printer, "a.gcode", 1);

        Assert.False(job.StartedByOctaGrid);
    }

    [Theory]
    [InlineData("part.gcode", false)]
    [InlineData("part.gcode", true)]
    [InlineData("other.gcode", false)]
    public async Task A_failed_start_leaves_an_earlier_unconfirmed_one_for_its_job(string secondFile, bool withoutSession)
    {
        var printer = await Printer();
        var file = await SendFromLibrary(printer, "part.gcode");
        _fixture.Link.Unconfirmed = typeof(StartPrintRequest);
        await Assert.ThrowsAsync<UnconfirmedCommandException>(() => Start(printer, "part.gcode", Choices));
        _fixture.Link.Unconfirmed = null;

        _time.Advance(TimeSpan.FromMinutes(5));
        _fixture.Link.WithoutSession = withoutSession ? typeof(StartPrintRequest) : null;
        _fixture.Link.Refused = withoutSession ? null : typeof(StartPrintRequest);
        var failure = await Record.ExceptionAsync(() => Start(printer, secondFile, new PrintStartChoices(Plate: 1)));
        Assert.IsType(withoutSession ? typeof(NotFoundException) : typeof(ValidationException), failure);

        // Earlier than the second start, beyond the clock tolerance: only the first one's own time fits.
        var job = await Report(printer, "part.gcode", -4);

        Assert.True(job.StartedByOctaGrid);
        Assert.Equal((_fixture.UserId, 2, file.Id, file.Sha256), (job.StartedByUserId, job.StartedPlate, job.LibraryFileId, job.LibraryFileSha256));
        Assert.Equal(Choices.Options, job.StartOptions);
    }

    [Fact]
    public async Task A_failed_start_brings_back_an_earlier_one_on_a_printer_with_older_jobs()
    {
        var printer = await Printer();

        // Jobs are saved with the clock starts are recorded with, so the old one is older than both starts.
        await using (var context = _fixture.NewContext(time: _time))
        {
            await new PrinterStateService(context).RecordStateChange(
                _fixture.AgentId,
                new PrinterStateChanged(printer, UniversalPrinterState.Idle, UniversalPrinterState.Printing, "old.gcode", _time.GetUtcNow()),
                new PrintStartMatch(),
                Token);
            Assert.Single(await context.PrintJobs.ToListAsync(Token));
        }

        _time.Advance(TimeSpan.FromMinutes(5));
        await Start(printer, "a.gcode", Choices);
        _time.Advance(TimeSpan.FromMinutes(1));
        _fixture.Link.Refused = typeof(StartPrintRequest);
        await Assert.ThrowsAsync<ValidationException>(() => Start(printer, "b.gcode", choices: null));

        await using var read = _fixture.NewContext();
        Assert.Equal("a.gcode", (await read.PrintStarts.SingleAsync(Token)).FileName);
    }

    [Fact]
    public async Task A_failed_start_does_not_bring_back_an_earlier_one_over_a_newer_start()
    {
        var printer = await Printer();
        await Start(printer, "a.gcode", Choices);
        await using var context = _fixture.NewContext();
        var starts = new PrintStartRecords(context, _time);
        var failed = await starts.RecordStartAsync(_fixture.UserId, printer, "a.gcode", choices: null, Token);
        _time.Advance(TimeSpan.FromSeconds(1));
        await Start(printer, "b.gcode", new PrintStartChoices(Plate: 3));

        await starts.ForgetStartAsync(failed!);

        Assert.Equal(3, (await Report(printer, "b.gcode", 1)).StartedPlate);
    }

    [Fact]
    public async Task A_failed_start_does_not_bring_back_an_earlier_one_once_a_job_took_the_record()
    {
        var printer = await Printer();
        await Start(printer, "a.gcode", Choices);
        await using var context = _fixture.NewContext();
        var starts = new PrintStartRecords(context, _time);
        var failed = await starts.RecordStartAsync(_fixture.UserId, printer, "a.gcode", choices: null, Token);
        await Report(printer, "a.gcode", 1);

        await starts.ForgetStartAsync(failed!);

        await Report(printer, "a.gcode", 2, UniversalPrinterState.Completed);
        Assert.False((await Report(printer, "a.gcode", 3)).StartedByOctaGrid);
    }

    [Fact]
    public async Task A_failed_start_does_not_bring_back_an_earlier_one_whose_print_was_reported_meanwhile()
    {
        var printer = await Printer();
        await Start(printer, "a.gcode", Choices);
        await using var context = _fixture.NewContext();
        var starts = new PrintStartRecords(context, _time);
        _time.Advance(TimeSpan.FromSeconds(1));
        var failed = await starts.RecordStartAsync(_fixture.UserId, printer, "b.gcode", choices: null, Token);
        await Report(printer, "a.gcode", 1);

        await starts.ForgetStartAsync(failed!);

        await Report(printer, "a.gcode", 2, UniversalPrinterState.Completed);
        Assert.False((await Report(printer, "a.gcode", 3)).StartedByOctaGrid);
        await using var read = _fixture.NewContext();
        Assert.Empty(await read.PrintStarts.ToListAsync(Token));
    }

    [Fact]
    public async Task A_failed_start_brings_back_an_earlier_one_whose_library_file_was_deleted_meanwhile()
    {
        var printer = await Printer();
        var file = await SendFromLibrary(printer, "part.gcode");
        await Start(printer, "part.gcode", Choices);
        await using var context = _fixture.NewContext();
        var starts = new PrintStartRecords(context, _time);
        _time.Advance(TimeSpan.FromSeconds(1));
        var failed = await starts.RecordStartAsync(_fixture.UserId, printer, "other.gcode", choices: null, Token);
        await using (var other = _fixture.NewContext())
        {
            await other.LibraryFiles.Where(f => f.Id == file.Id).ExecuteDeleteAsync(Token);
        }

        await starts.ForgetStartAsync(failed!);

        var job = await Report(printer, "part.gcode", 1);
        Assert.Equal(2, job.StartedPlate);
        Assert.Null(job.LibraryFileId);
        Assert.Equal(file.Sha256, job.LibraryFileSha256);
    }

    [Fact]
    public async Task Overlapping_starts_that_both_fail_leave_nothing_when_the_later_one_fails_first()
    {
        var printer = await Printer();
        await using var firstContext = _fixture.NewContext();
        await using var secondContext = _fixture.NewContext();
        var firstStarts = new PrintStartRecords(firstContext, _time);
        var secondStarts = new PrintStartRecords(secondContext, _time);
        var first = await firstStarts.RecordStartAsync(_fixture.UserId, printer, "a.gcode", Choices, Token);
        _time.Advance(TimeSpan.FromSeconds(1));
        var second = await secondStarts.RecordStartAsync(_fixture.UserId, printer, "a.gcode", choices: null, Token);

        await secondStarts.ForgetStartAsync(second!);
        await firstStarts.ForgetStartAsync(first!);

        Assert.False((await Report(printer, "a.gcode", 1)).StartedByOctaGrid);
    }

    [Fact]
    public async Task A_file_uploaded_directly_over_a_library_copy_is_not_the_library_file()
    {
        var printer = await Printer();
        await SendFromLibrary(printer, "part.gcode");
        await using (var context = _fixture.NewContext())
        {
            await Commands(context).UploadFile(_fixture.UserId, printer, new MemoryStream("G29\n"u8.ToArray()), "part.gcode", overwrite: true, Token);
        }

        await Start(printer, "part.gcode", choices: null);
        var job = await Report(printer, "part.gcode", 1);

        Assert.True(job.StartedByOctaGrid);
        Assert.Null(job.LibraryFileId);
    }

    [Fact]
    public async Task A_library_copy_that_an_unanswered_upload_may_have_replaced_is_not_the_library_file()
    {
        var printer = await Printer();
        await SendFromLibrary(printer, "part.gcode");
        _fixture.Link.TimedOut = typeof(StorePrinterFileRequest);
        await using (var context = _fixture.NewContext())
        {
            await Assert.ThrowsAsync<AgentTimeoutException>(() => Commands(context).UploadFile(
                _fixture.UserId, printer, new MemoryStream("G29\n"u8.ToArray()), "part.gcode", overwrite: true, Token));
        }

        await Start(printer, "part.gcode", choices: null);
        var job = await Report(printer, "part.gcode", 1);

        Assert.True(job.StartedByOctaGrid);
        Assert.Null(job.LibraryFileId);
    }

    [Fact]
    public async Task A_file_the_printer_rewrote_on_receipt_is_still_the_library_file()
    {
        const long StoredSize = 1_000;
        var printer = await Printer();
        _fixture.Link.Files.Add(new PrintMetadata("part.gcode", StoredSize, null, null, null));
        var file = await SendFromLibrary(printer, "part.gcode");
        await Start(printer, "part.gcode", choices: null);
        var job = await Report(printer, "part.gcode", 1);
        _fixture.Link.JobDetails["part.gcode"] = new PrintJobDetails("part.gcode", StoredSize, null);

        await using (var context = _fixture.NewContext())
        {
            await new PrintJobFileDetails(context, _fixture.Link).RecordAsync(job.Id, Token);
        }

        Assert.NotEqual(StoredSize, file.SizeBytes);
        Assert.Equal(file.Id, (await Load(job.Id)).LibraryFileId);
    }

    private async Task<Guid> Printer()
    {
        _fixture.Link.Connectors.Add(
            new ConnectorDescriptor(ConnectorId, "Printer", "1.0.0", "Acme", ConnectorCapabilities.Files, []) { UploadExtensions = [".gcode", ".3mf"] });
        return (await _fixture.CreatePrinter(agentId: _fixture.AgentId)).Id;
    }

    private async Task Start(Guid printerId, string fileName, PrintStartChoices? choices)
    {
        await using var context = _fixture.NewContext();
        await Commands(context).StartPrint(_fixture.UserId, printerId, fileName, choices, Token);
    }

    private async Task<LibraryFile> SendFromLibrary(Guid printerId, string fileName)
    {
        await using var context = _fixture.NewContext();
        var library = _folder.Service(context, printers: Commands(context));
        var root = await library.GetLibrary(_fixture.UserId, _fixture.WorkspaceId, Token);
        var added = await library.AddFile(_fixture.UserId, root.RootFolderId, new MemoryStream("G28\n"u8.ToArray()), fileName, Token);
        await library.Send(_fixture.UserId, added.Id, printerId, overwrite: true, Token);
        return await context.LibraryFiles.AsNoTracking().SingleAsync(f => f.Id == added.Id, Token);
    }

    // The printer reports the job minutes after the clock's now, which is when starts are recorded.
    private async Task<PrintJob> Report(Guid printerId, string fileName, int minutesLater, UniversalPrinterState state = UniversalPrinterState.Printing)
    {
        await using (var context = _fixture.NewContext())
        {
            var previous = state == UniversalPrinterState.Printing ? UniversalPrinterState.Idle : UniversalPrinterState.Printing;
            await new PrinterStateService(context).RecordStateChange(
                _fixture.AgentId,
                new PrinterStateChanged(printerId, previous, state, fileName, _time.GetUtcNow().AddMinutes(minutesLater)),
                new PrintStartMatch(),
                Token);
        }

        await using var read = _fixture.NewContext();
        return await read.PrintJobs.AsNoTracking().OrderByDescending(j => j.StartedAt).ThenByDescending(j => j.CreatedAt)
            .FirstAsync(j => j.PrinterId == printerId, Token);
    }

    private async Task<PrintJob> Load(Guid jobId)
    {
        await using var context = _fixture.NewContext();
        return await context.PrintJobs.AsNoTracking().SingleAsync(j => j.Id == jobId, Token);
    }

    private PrinterCommandsService Commands(OctaGridContext context) =>
        new(TestAccess.For(context), AgentLinkFixture.Routing(context), _fixture.Secrets(context), _fixture.Link, _fixture.Connectors, new PrintStartRecords(context, _time));
}
