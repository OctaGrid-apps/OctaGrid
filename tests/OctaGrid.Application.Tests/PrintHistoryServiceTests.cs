using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Services;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.PrintHistory;
using OctaGrid.Protocol.Printers;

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
        var sample = await RecordSample();

        var statistics = await Statistics(new GetPrintStatisticsQuery());

        Assert.Equal(
            new PrintTotals(2, 1, 1, 1, TimeSpan.FromMinutes(110), 1, 1800, 3, 2d / 3) { JobsWithoutFilamentGrams = 5 },
            statistics.Totals);
        Assert.Equal(
            [
                new PrinterPrintStatistics(sample.AlphaId, "Alpha", new PrintTotals(1, 1, 1, 0, TimeSpan.FromMinutes(80), 0, 1300, 2, 0.5) { JobsWithoutFilamentGrams = 3 }),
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
        var sample = await RecordSample();

        var alpha = await Statistics(new GetPrintStatisticsQuery { PrinterIds = [sample.AlphaId] });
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
        var sample = await RecordSample();

        var page = await History(new GetPrintHistoryQuery());

        Assert.Null(page.NextCursor);
        Assert.Equal(
            [
                ("Alpha", (PrintOutcome?)null),
                ("Bravo", PrintOutcome.Unknown),
                ("Bravo", PrintOutcome.Completed),
                ("Alpha", PrintOutcome.Cancelled),
                ("Alpha", PrintOutcome.Failed),
                ("Alpha", PrintOutcome.Completed),
            ],
            page.Jobs.Select(j => (j.PrinterName, j.Outcome)));
        Assert.All(page.Jobs.Where(j => j.PrinterName == "Bravo"), j => Assert.Null(j.PrinterId));
        Assert.All(page.Jobs.Where(j => j.PrinterName == "Alpha"), j => Assert.Equal(sample.AlphaId, j.PrinterId));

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
        var sample = await RecordSample();

        var outcomes = await History(new GetPrintHistoryQuery { Outcomes = [PrintOutcome.Failed, PrintOutcome.Unknown] });
        var alpha = await History(new GetPrintHistoryQuery { PrinterIds = [sample.AlphaId] });
        var range = await History(new GetPrintHistoryQuery { From = Day.AddDays(1), To = Day.AddDays(3) });

        Assert.Equal([PrintOutcome.Unknown, PrintOutcome.Failed], outcomes.Jobs.Select(j => j.Outcome!.Value));
        Assert.Equal(4, alpha.Jobs.Count);
        Assert.All(alpha.Jobs, j => Assert.Equal(sample.AlphaId, j.PrinterId));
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

    public static TheoryData<GetPrintHistoryQuery> RefusedHistoryQueries => new()
    {
        new GetPrintHistoryQuery { Limit = 0 },
        new GetPrintHistoryQuery { Limit = GetPrintHistoryQuery.MaxLimit + 1 },
        new GetPrintHistoryQuery { From = Day, To = Day },
        new GetPrintHistoryQuery { Cursor = "not-a-cursor" },
        new GetPrintHistoryQuery { Outcomes = [(PrintOutcome)42] },
        new GetPrintHistoryQuery { PrinterIds = Enumerable.Range(0, GetPrintHistoryQuery.MaxPrinters + 1).Select(_ => Guid.NewGuid()).ToList() },
        new GetPrintHistoryQuery { MaterialTypes = [""] },
        new GetPrintHistoryQuery { MaterialTypes = [new string('x', GetPrintHistoryQuery.MaxMaterialTypeLength + 1)] },
        new GetPrintHistoryQuery { MaterialTypes = Enumerable.Range(0, GetPrintHistoryQuery.MaxMaterialTypes + 1).Select(i => $"M{i}").ToList() },
    };

    [Theory]
    [MemberData(nameof(RefusedHistoryQueries))]
    public async Task History_refuses_a_query_out_of_bounds(GetPrintHistoryQuery query)
    {
        await Assert.ThrowsAsync<ValidationException>(() => History(query));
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

    private async Task<PrintStatisticsResponse> Statistics(GetPrintStatisticsQuery query)
    {
        await using var context = _fixture.NewContext();
        return await Service(context).GetStatistics(_fixture.UserId, _fixture.WorkspaceId, query, Token);
    }

    // Statistics and listing never read an image, so the store is never asked.
    private static PrintHistoryService Service(Data.OctaGridContext context) =>
        new(context, TestAccess.For(context), new FolderPrintPictureStore(Path.Combine(Path.GetTempPath(), "octagrid-unused")));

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
                Previous = UniversalPrinterState.Printing, FileName = file, Progress = progress, FilamentUsedMm = filamentMm,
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
