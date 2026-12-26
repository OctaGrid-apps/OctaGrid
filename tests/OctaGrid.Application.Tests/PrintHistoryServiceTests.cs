using Microsoft.EntityFrameworkCore;
using OctaGrid.Application.Agents;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Services;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Printers;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Application.Tests;

/// <summary>
/// The history lists every job, newest first, in pages that later jobs do not shift; the statistics add up only ended
/// jobs, deleted printers' included. The sample, by hand:
/// Alpha: completed (50 min, 1000 mm), failed (20 min, 300 mm), cancelled (10 min), and one still running.
/// Bravo, deleted: completed (30 min, 500 mm), and one running when it was deleted, so ended as unknown with no time.
/// </summary>
public sealed class PrintHistoryServiceTests : IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly AgentLinkFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Statistics_add_up_ended_jobs_in_all_and_per_printer()
    {
        var (AlphaId, _) = await RecordSample();

        var statistics = await Statistics(new GetPrintStatisticsQuery());

        Assert.Equal(
            new PrintTotals(2, 1, 1, 1, TimeSpan.FromMinutes(110), 1, 1800, 3, 2d / 3) { JobsWithoutFilamentGrams = 5 },
            statistics.Totals);
        Assert.Equal(
            [
                new PrinterPrintStatistics(AlphaId, "Alpha", new PrintTotals(1, 1, 1, 0, TimeSpan.FromMinutes(80), 0, 1300, 2, 0.5) { JobsWithoutFilamentGrams = 3 }),
                new PrinterPrintStatistics(null, "Bravo", new PrintTotals(1, 0, 0, 1, TimeSpan.FromMinutes(30), 1, 500, 1, 1) { JobsWithoutFilamentGrams = 2 }),
            ],
            statistics.Printers);
    }

    [Fact]
    public async Task Statistics_list_printers_with_the_same_name_in_id_order()
    {
        var printers = new[] { await _fixture.CreatePrinter(), await _fixture.CreatePrinter(), await _fixture.CreatePrinter() };
        foreach (var printer in printers)
        {
            await Record(printer.Id, "Printer", Day, UniversalPrinterState.Completed, 10, null);
        }

        var statistics = await Statistics(new GetPrintStatisticsQuery());

        Assert.Equal(printers.Select(p => (Guid?)p.Id).Order(), statistics.Printers.Select(p => p.PrinterId));
    }

    [Fact]
    public async Task Statistics_count_only_the_asked_printers_and_start_range()
    {
        var (AlphaId, _) = await RecordSample();

        var alpha = await Statistics(new GetPrintStatisticsQuery { PrinterIds = [AlphaId] });
        var range = await Statistics(new GetPrintStatisticsQuery { From = Day.AddDays(1), To = Day.AddDays(3) });

        Assert.Equal(new PrintTotals(1, 1, 1, 0, TimeSpan.FromMinutes(80), 0, 1300, 2, 0.5) { JobsWithoutFilamentGrams = 3 }, alpha.Totals);
        Assert.Equal(new PrintTotals(0, 1, 1, 0, TimeSpan.FromMinutes(30), 0, 300, 1, 0) { JobsWithoutFilamentGrams = 2 }, range.Totals);
    }

    [Fact]
    public async Task Statistics_without_ended_jobs_are_zero_with_no_success_rate()
    {
        var statistics = await Statistics(new GetPrintStatisticsQuery());

        Assert.Equal(new PrintTotals(0, 0, 0, 0, TimeSpan.Zero, 0, 0, 0, null), statistics.Totals);
        Assert.Empty(statistics.Printers);
    }

    [Fact]
    public async Task History_lists_every_job_newest_first_with_its_printer_and_measurements()
    {
        var (AlphaId, _) = await RecordSample();

        var page = await History(new GetPrintHistoryQuery());

        Assert.Null(page.NextCursor);
        Assert.Equal(
            [
                ("Alpha", null),
                ("Bravo", PrintOutcome.Unknown),
                ("Bravo", PrintOutcome.Completed),
                ("Alpha", PrintOutcome.Cancelled),
                ("Alpha", PrintOutcome.Failed),
                ("Alpha", PrintOutcome.Completed),
            ],
            page.Jobs.Select(j => (j.PrinterName, j.Outcome)));
        Assert.All(page.Jobs.Where(j => j.PrinterName == "Bravo"), j => Assert.Null(j.PrinterId));
        Assert.All(page.Jobs.Where(j => j.PrinterName == "Alpha"), j => Assert.Equal(AlphaId, j.PrinterId));

        var failed = page.Jobs[4];
        Assert.Equal(Day.AddDays(1), failed.StartedAt);
        Assert.Equal(TimeSpan.FromMinutes(20), failed.PrintDuration);
        Assert.Equal(300, failed.FilamentUsedMm);
        Assert.Equal("Nozzle clog", failed.FailureMessage);
        Assert.True(failed.StartObserved);
        Assert.True(failed.EndObserved);
    }

    [Fact]
    public async Task History_pages_stay_put_when_a_newer_job_arrives()
    {
        await RecordSample();

        var first = await History(new GetPrintHistoryQuery { Limit = 2 });
        await AddEnded(Day.AddDays(30));
        var second = await History(new GetPrintHistoryQuery { Limit = 2, Cursor = first.NextCursor });
        var third = await History(new GetPrintHistoryQuery { Limit = 2, Cursor = second.NextCursor });

        Assert.Equal([Day.AddDays(5), Day.AddDays(4)], first.Jobs.Select(j => j.StartedAt));
        Assert.Equal([Day.AddDays(3), Day.AddDays(2)], second.Jobs.Select(j => j.StartedAt));
        Assert.Equal([Day.AddDays(1), Day], third.Jobs.Select(j => j.StartedAt));
        Assert.Null(third.NextCursor);
    }

    [Fact]
    public async Task History_pages_through_jobs_that_started_at_the_same_time()
    {
        var ids = new[] { await AddEnded(Day), await AddEnded(Day), await AddEnded(Day) };

        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await History(new GetPrintHistoryQuery { Limit = 1, Cursor = cursor });
            seen.AddRange(page.Jobs.Select(j => j.Id));
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        Assert.Equal(ids.Order(), seen.Order());
    }

    [Fact]
    public async Task History_lists_only_the_asked_outcomes_printers_and_start_range()
    {
        var (AlphaId, _) = await RecordSample();

        var outcomes = await History(new GetPrintHistoryQuery { Outcomes = [PrintOutcome.Failed, PrintOutcome.Unknown] });
        var alpha = await History(new GetPrintHistoryQuery { PrinterIds = [AlphaId] });
        var range = await History(new GetPrintHistoryQuery { From = Day.AddDays(1), To = Day.AddDays(3) });

        Assert.Equal([PrintOutcome.Unknown, PrintOutcome.Failed], outcomes.Jobs.Select(j => j.Outcome!.Value));
        Assert.Equal(4, alpha.Jobs.Count);
        Assert.All(alpha.Jobs, j => Assert.Equal(AlphaId, j.PrinterId));
        Assert.Equal([Day.AddDays(2), Day.AddDays(1)], range.Jobs.Select(j => j.StartedAt));
    }

    [Fact]
    public async Task Statistics_add_up_grams_measured_and_estimated_in_all_and_per_material()
    {
        var printer = await _fixture.CreatePrinter();
        // 2050 of 4100 mm at 12.5 g: 6.25 g measured. 40% of 20 g: 8 g estimated. Completed without length: 10 g estimated.
        await RecordMaterial(printer.Id, Day, "PLA", UniversalPrinterState.Cancelled, grams: 12.5, mm: 4100, filamentMm: 2050);
        await RecordMaterial(printer.Id, Day.AddDays(1), "PETG", UniversalPrinterState.Failed, grams: 20, progress: 0.4);
        await RecordMaterial(printer.Id, Day.AddDays(2), "PLA", UniversalPrinterState.Completed, grams: 10);
        await RecordMaterial(printer.Id, Day.AddDays(3), material: null, UniversalPrinterState.Completed, grams: null);

        var statistics = await Statistics(new GetPrintStatisticsQuery());
        var pla = await Statistics(new GetPrintStatisticsQuery { MaterialTypes = ["PLA"] });

        Assert.Equal((6.25, 18d, 1), (statistics.Totals.MeasuredFilamentGrams, statistics.Totals.EstimatedFilamentGrams, statistics.Totals.JobsWithoutFilamentGrams));
        Assert.Equal(
            [("PETG", 0d, 8d, 1), ("PLA", 6.25, 10d, 2), (null, 0d, 0d, 1)],
            statistics.Materials.Select(m => (m.MaterialType, m.Totals.MeasuredFilamentGrams, m.Totals.EstimatedFilamentGrams, m.Totals.Completed + m.Totals.Failed + m.Totals.Cancelled)));
        Assert.Equal(["PLA"], pla.Materials.Select(m => m.MaterialType));
        Assert.Equal(2, pla.Totals.Completed + pla.Totals.Cancelled);
    }

    [Fact]
    public async Task History_shows_a_jobs_material_planned_values_and_grams_and_lists_only_the_asked_materials()
    {
        var printer = await _fixture.CreatePrinter();
        await RecordMaterial(printer.Id, Day, "PLA", UniversalPrinterState.Failed, grams: 20, progress: 0.4);
        await RecordMaterial(printer.Id, Day.AddDays(1), "PETG", UniversalPrinterState.Completed, grams: 12.5, mm: 4100, filamentMm: 4100);
        await RecordMaterial(printer.Id, Day.AddDays(2), material: null, UniversalPrinterState.Completed, grams: null);

        var pla = Assert.Single((await History(new GetPrintHistoryQuery { MaterialTypes = ["PLA"] })).Jobs);
        var both = await History(new GetPrintHistoryQuery { MaterialTypes = ["PLA", "PETG"] });

        Assert.Equal(("PLA", "part.gcode.3mf", TimeSpan.FromHours(1), 20d), (pla.MaterialType, pla.PrinterFileName, pla.PlannedDuration!.Value, pla.PlannedFilamentGrams!.Value));
        Assert.Equal(["FF0000"], pla.Colors);
        Assert.Equal((8d, true), (pla.FilamentUsedGrams!.Value, pla.FilamentUsedEstimated!.Value));
        Assert.Equal(["PETG", "PLA"], both.Jobs.Select(j => j.MaterialType!));
        Assert.Equal((12.5, false), (both.Jobs[0].FilamentUsedGrams!.Value, both.Jobs[0].FilamentUsedEstimated!.Value));
    }

    private static GetPrintHistoryQuery RefusedHistoryQuery(string problem) => problem switch
    {
        "zero limit" => new GetPrintHistoryQuery { Limit = 0 },
        "limit too large" => new GetPrintHistoryQuery { Limit = GetPrintHistoryQuery.MaxLimit + 1 },
        "empty range" => new GetPrintHistoryQuery { From = Day, To = Day },
        "bad cursor" => new GetPrintHistoryQuery { Cursor = "not-a-cursor" },
        "unknown outcome" => new GetPrintHistoryQuery { Outcomes = [(PrintOutcome)42] },
        "too many printers" => new GetPrintHistoryQuery { PrinterIds = Enumerable.Range(0, GetPrintHistoryQuery.MaxPrinters + 1).Select(_ => Guid.NewGuid()).ToList() },
        "empty material" => new GetPrintHistoryQuery { MaterialTypes = [""] },
        "material too long" => new GetPrintHistoryQuery { MaterialTypes = [new string('x', GetPrintHistoryQuery.MaxMaterialTypeLength + 1)] },
        "too many materials" => new GetPrintHistoryQuery { MaterialTypes = Enumerable.Range(0, GetPrintHistoryQuery.MaxMaterialTypes + 1).Select(i => $"M{i}").ToList() },
        _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, null),
    };

    [Theory]
    [InlineData("zero limit")]
    [InlineData("limit too large")]
    [InlineData("empty range")]
    [InlineData("bad cursor")]
    [InlineData("unknown outcome")]
    [InlineData("too many printers")]
    [InlineData("empty material")]
    [InlineData("material too long")]
    [InlineData("too many materials")]
    public async Task History_refuses_a_query_out_of_bounds(string problem)
    {
        await Assert.ThrowsAsync<ValidationException>(() => History(RefusedHistoryQuery(problem)));
    }

    [Fact]
    public async Task Statistics_refuse_a_range_that_ends_before_it_starts()
    {
        await Assert.ThrowsAsync<ValidationException>(() => Statistics(new GetPrintStatisticsQuery { From = Day, To = Day.AddDays(-1) }));
    }

    private async Task<PrintHistoryPage> History(GetPrintHistoryQuery query)
    {
        await using var context = _fixture.NewContext();
        return await Service(context).GetHistory(_fixture.UserId, _fixture.WorkspaceId, query, Token);
    }

    private const string PrintedFile = "part.gcode";
    private const long PrintedSize = 2048;
    private static readonly DateTimeOffset PrintedModifiedAt = Day.AddHours(-1);

    [Fact]
    public async Task A_repeat_uses_the_printers_file_while_its_size_and_time_are_the_printed_ones_and_keeps_the_choices()
    {
        var printer = await ReadyPrinter();
        var job = await RecordRepeatable(printer, new PrintStartChoices(2, new Dictionary<string, string> { ["timelapse"] = "true" }));
        _fixture.Link.Files.Add(new PrintMetadata(PrintedFile, PrintedSize, null, null, null, PrintedModifiedAt, null));

        var plan = await RepeatPlan(job);

        Assert.Equal(PrintRepeatSource.Printer, plan.Source);
        Assert.Equal(PrintedFile, plan.FileName);
        Assert.Equal(printer, plan.PrinterId);
        Assert.Equal(2, plan.Choices.Plate);
        Assert.Equal("true", plan.Choices.Options!["timelapse"]);
        Assert.Null(plan.Unavailable);
    }

    [Theory]
    [InlineData(PrintedSize + 1, 0)]
    [InlineData(PrintedSize, 1)]
    public async Task A_repeat_warns_when_the_printers_file_of_that_name_changed(long size, int laterMinutes)
    {
        var printer = await ReadyPrinter();
        var job = await RecordRepeatable(printer);
        _fixture.Link.Files.Add(new PrintMetadata(PrintedFile, size, null, null, null, PrintedModifiedAt.AddMinutes(laterMinutes), null));

        var plan = await RepeatPlan(job);

        Assert.Equal(PrintRepeatSource.ChangedOnPrinter, plan.Source);
        Assert.Equal(PrintedFile, plan.FileName);
    }

    [Fact]
    public async Task A_repeat_prefers_the_library_file_it_was_sent_from_over_a_changed_printer_file()
    {
        var printer = await ReadyPrinter();
        var sent = await AddLibraryFile(PrintedFile, "abc");
        var job = await RecordRepeatable(printer, library: sent);
        _fixture.Link.Files.Add(new PrintMetadata(PrintedFile, PrintedSize + 1, null, null, null, PrintedModifiedAt, null));

        var plan = await RepeatPlan(job);

        Assert.Equal(PrintRepeatSource.LibraryFile, plan.Source);
        Assert.Equal(sent.Id, plan.LibraryFileId);
        Assert.Equal(PrintedFile, plan.FileName);
        Assert.True(plan.ReplacesPrinterFile);
    }

    [Fact]
    public async Task A_repeat_finds_a_library_file_with_the_same_content_once_the_one_sent_is_gone()
    {
        var printer = await ReadyPrinter();
        var sent = await AddLibraryFile(PrintedFile, "abc");
        var job = await RecordRepeatable(printer, library: sent);
        await DeleteLibraryFile(sent.Id);
        var same = await AddLibraryFile("renamed.gcode", "abc");
        await AddLibraryFile(PrintedFile, "other");

        var plan = await RepeatPlan(job);

        Assert.Equal(PrintRepeatSource.SameContentInLibrary, plan.Source);
        Assert.Equal(same.Id, plan.LibraryFileId);
        Assert.Equal("renamed.gcode", plan.FileName);
    }

    [Fact]
    public async Task A_repeat_only_suggests_a_library_file_of_the_same_name()
    {
        var printer = await ReadyPrinter();
        var job = await RecordRepeatable(printer);
        var named = await AddLibraryFile("PART.gcode", "other");

        var plan = await RepeatPlan(job);

        Assert.Equal(PrintRepeatSource.SameNameInLibrary, plan.Source);
        Assert.Equal(named.Id, plan.LibraryFileId);
    }

    [Fact]
    public async Task A_repeat_without_the_file_anywhere_says_it_is_not_found()
    {
        var job = await RecordRepeatable(await ReadyPrinter());
        _fixture.Link.Files.Add(new PrintMetadata("other.gcode", PrintedSize, null, null, null, PrintedModifiedAt, null));

        var plan = await RepeatPlan(job);

        Assert.Equal(PrintRepeatSource.None, plan.Source);
        Assert.Equal(PrintRepeatUnavailable.FileNotFound, plan.Unavailable);
        Assert.Null(plan.FileName);
    }

    [Theory]
    [InlineData(UniversalPrinterState.Printing, PrintRepeatUnavailable.PrinterBusy)]
    [InlineData(UniversalPrinterState.Paused, PrintRepeatUnavailable.PrinterBusy)]
    [InlineData(UniversalPrinterState.Preparing, PrintRepeatUnavailable.PrinterBusy)]
    [InlineData(UniversalPrinterState.Error, PrintRepeatUnavailable.PrinterError)]
    [InlineData(UniversalPrinterState.Offline, PrintRepeatUnavailable.PrinterOffline)]
    [InlineData(null, PrintRepeatUnavailable.PrinterOffline)]
    public async Task A_repeat_on_a_printer_that_is_not_free_says_why_without_asking_the_agent(
        UniversalPrinterState? state, PrintRepeatUnavailable reason)
    {
        var printer = (await _fixture.CreatePrinter()).Id;
        if (state is { } observed)
        {
            await Observe(printer, observed);
        }

        var job = await RecordRepeatable(printer);
        _fixture.Link.Sent.Clear();

        var plan = await RepeatPlan(job);

        Assert.Equal(reason, plan.Unavailable);
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task A_repeat_whose_agent_cannot_be_reached_says_the_printer_is_offline()
    {
        var job = await RecordRepeatable(await ReadyPrinter());
        _fixture.Link.Unreachable.Add(_fixture.AgentId);

        var plan = await RepeatPlan(job);

        Assert.Equal(PrintRepeatUnavailable.PrinterOffline, plan.Unavailable);
    }

    [Fact]
    public async Task A_repeat_whose_agent_does_not_answer_in_time_says_the_printer_is_offline()
    {
        var job = await RecordRepeatable(await ReadyPrinter());
        _fixture.Link.TimedOut = typeof(ListPrinterFilesRequest);

        var plan = await RepeatPlan(job);

        Assert.Equal(PrintRepeatUnavailable.PrinterOffline, plan.Unavailable);
    }

    [Fact]
    public async Task A_repeat_on_a_printer_whose_session_is_not_running_says_it_is_offline()
    {
        var job = await RecordRepeatable(await ReadyPrinter());
        _fixture.Link.WithoutSession = typeof(ListPrinterFilesRequest);

        var plan = await RepeatPlan(job);

        Assert.Equal(PrintRepeatUnavailable.PrinterOffline, plan.Unavailable);
    }

    [Fact]
    public async Task A_repeat_on_a_printer_that_cannot_list_its_files_says_so()
    {
        var job = await RecordRepeatable(await ReadyPrinter());
        _fixture.Link.Refused = typeof(ListPrinterFilesRequest);

        var plan = await RepeatPlan(job);

        Assert.Equal(PrintRepeatUnavailable.NoFileStorage, plan.Unavailable);
    }

    [Fact]
    public async Task A_repeat_of_a_deleted_printers_print_says_the_printer_is_gone()
    {
        var printer = await ReadyPrinter();
        var job = await RecordRepeatable(printer);
        await using (var context = _fixture.NewContext())
        {
            await _fixture.Printers(context).Delete(_fixture.UserId, printer, Token);
        }

        var plan = await RepeatPlan(job);

        Assert.Equal(PrintRepeatUnavailable.PrinterDeleted, plan.Unavailable);
        Assert.Null(plan.PrinterId);
    }

    [Fact]
    public async Task A_repeat_of_an_unknown_job_is_not_found()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => RepeatPlan(Guid.NewGuid()));
    }

    private async Task<PrintRepeatPlan> RepeatPlan(Guid jobId)
    {
        await using var context = _fixture.NewContext();
        return await Service(context).GetRepeatPlan(_fixture.UserId, jobId, Token);
    }

    private async Task<Guid> ReadyPrinter()
    {
        var printer = (await _fixture.CreatePrinter()).Id;
        await Observe(printer, UniversalPrinterState.Completed);
        return printer;
    }

    private async Task Observe(Guid printerId, UniversalPrinterState state)
    {
        await using var context = _fixture.NewContext();
        var printer = await context.Printers.SingleAsync(p => p.Id == printerId, Token);
        printer.ObserveState(state, Day);
        await context.SaveChangesAsync(Token);
    }

    // A print OctaGrid started, whose file details were read while it ran.
    private async Task<Guid> RecordRepeatable(Guid printerId, PrintStartChoices? choices = null, LibraryFile? library = null)
    {
        var job = PrintJob.Start(_fixture.WorkspaceId, printerId, "Printer", PrintedFile, Day);
        var copy = library is null ? null : LibraryFileCopy.Record(library, printerId, PrintedFile, PrintedSize, Day);
        job.TakeStart(PrintStart.Record(_fixture.WorkspaceId, printerId, _fixture.UserId, PrintedFile, choices, copy, Day));
        job.RecordFileDetails(new PrintFileDetails(PrintedFile, PrintedSize, PrintedModifiedAt, null, null, null, null, []));
        await using var context = _fixture.NewContext();
        context.PrintJobs.Add(job);
        await context.SaveChangesAsync(Token);
        return job.Id;
    }

    private async Task<LibraryFile> AddLibraryFile(string name, string sha256)
    {
        await using var context = _fixture.NewContext();
        var library = await context.Libraries.Include(l => l.Folders).FirstOrDefaultAsync(l => l.WorkspaceId == _fixture.WorkspaceId, Token);
        if (library is null)
        {
            library = Data.Models.Library.Create(_fixture.WorkspaceId);
            context.Libraries.Add(library);
        }

        var file = LibraryFile.Create(
            Guid.NewGuid(), _fixture.WorkspaceId, library.Root.Id, _fixture.UserId, name, LibraryFileKind.Gcode, PrintedSize, sha256, new LibraryDetails(), null);
        context.LibraryFiles.Add(file);
        await context.SaveChangesAsync(Token);
        return file;
    }

    private async Task DeleteLibraryFile(Guid fileId)
    {
        await using var context = _fixture.NewContext();
        context.LibraryFiles.Remove(await context.LibraryFiles.SingleAsync(f => f.Id == fileId, Token));
        await context.SaveChangesAsync(Token);
    }

    private async Task<PrintStatisticsResponse> Statistics(GetPrintStatisticsQuery query)
    {
        await using var context = _fixture.NewContext();
        return await Service(context).GetStatistics(_fixture.UserId, _fixture.WorkspaceId, query, Token);
    }

    // Statistics and listing never read an image, so the store is never asked.
    private PrintHistoryService Service(Data.OctaGridContext context)
    {
        var access = TestAccess.For(context);
        var printers = new PrinterCommandsService(access, new PrinterRouting(context, access), _fixture.Secrets(context), _fixture.Link, _fixture.Connectors, new PrintStartRecords(context));
        return new(context, access, new FolderPrintPictureStore(Path.Combine(Path.GetTempPath(), "octagrid-unused")), printers);
    }

    private async Task<(Guid AlphaId, Guid BravoId)> RecordSample()
    {
        var alpha = await _fixture.CreatePrinter();
        var bravo = await _fixture.CreatePrinter();

        await Record(alpha.Id, "Printer", Day, UniversalPrinterState.Completed, 50, 1000);
        await Record(alpha.Id, "Printer", Day.AddDays(1), UniversalPrinterState.Failed, 20, 300, "Nozzle clog");
        await Record(alpha.Id, "Printer", Day.AddDays(2), UniversalPrinterState.Cancelled, 10, null);
        await Record(bravo.Id, "Bravo", Day.AddDays(3), UniversalPrinterState.Completed, 30, 500);
        await Record(bravo.Id, "Bravo", Day.AddDays(4), end: null, minutes: null, filamentMm: null);
        await Record(alpha.Id, "Printer", Day.AddDays(5), end: null, minutes: null, filamentMm: null);

        await using var context = _fixture.NewContext();
        var printers = _fixture.Printers(context);
        await printers.UpdateIdentity(_fixture.UserId, alpha.Id, new UpdatePrinterIdentityRequest("Alpha"), Token);
        await printers.Delete(_fixture.UserId, bravo.Id, Token);
        return (alpha.Id, bravo.Id);
    }

    // A print seen from its start; with an end state, seen to its end an hour later with what the printer measured.
    private async Task Record(
        Guid printerId, string printerName, DateTimeOffset startedAt, UniversalPrinterState? end, int? minutes, double? filamentMm,
        string? failureMessage = null)
    {
        const string file = "part.gcode";
        var job = PrintJob.Follow(
            null, _fixture.WorkspaceId, printerId, printerName,
            new PrinterObservation(UniversalPrinterState.Printing, startedAt) { Previous = UniversalPrinterState.Idle, FileName = file })!;
        if (end is { } state)
        {
            PrintJob.Follow(
                job, _fixture.WorkspaceId, printerId, printerName,
                new PrinterObservation(state, startedAt.AddHours(1))
                {
                    Previous = UniversalPrinterState.Printing,
                    FileName = file,
                    PrintDuration = minutes is { } m ? TimeSpan.FromMinutes(m) : null,
                    FilamentUsedMm = filamentMm,
                    FailureMessage = failureMessage,
                });
        }

        await using var context = _fixture.NewContext();
        context.PrintJobs.Add(job);
        await context.SaveChangesAsync(Token);
    }

    // A print whose file details were read while it ran, ended an hour after its start.
    private async Task RecordMaterial(
        Guid printerId, DateTimeOffset startedAt, string? material, UniversalPrinterState end, double? grams, double? mm = null,
        double? filamentMm = null, double? progress = null)
    {
        const string file = "part.gcode";
        var job = PrintJob.Start(_fixture.WorkspaceId, printerId, "Printer", file, startedAt);
        job.RecordFileDetails(new PrintFileDetails($"{file}.3mf", 2048, null, TimeSpan.FromHours(1), grams, mm, material, ["ff0000"]));
        PrintJob.Follow(
            job, _fixture.WorkspaceId, printerId, "Printer",
            new PrinterObservation(end, startedAt.AddHours(1))
            {
                Previous = UniversalPrinterState.Printing,
                FileName = file,
                Progress = progress,
                FilamentUsedMm = filamentMm,
            });

        await using var context = _fixture.NewContext();
        context.PrintJobs.Add(job);
        await context.SaveChangesAsync(Token);
    }

    private async Task<Guid> AddEnded(DateTimeOffset startedAt)
    {
        var printer = await _fixture.CreatePrinter();
        var job = PrintJob.Start(_fixture.WorkspaceId, printer.Id, "Printer", "part.gcode", startedAt);
        job.Finish(PrintJobOutcome.Completed, startedAt.AddMinutes(30));
        await using var context = _fixture.NewContext();
        context.PrintJobs.Add(job);
        await context.SaveChangesAsync(Token);
        return job.Id;
    }
}
