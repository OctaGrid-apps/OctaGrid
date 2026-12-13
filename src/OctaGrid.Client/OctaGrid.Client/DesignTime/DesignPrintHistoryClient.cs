using OctaGrid.Client.Contracts;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Client.DesignTime;

/// <summary>A sample print history for the designer and for tests, on the design printers.</summary>
internal sealed class DesignPrintHistoryClient : IPrintHistoryClient
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyList<PrintJobResponse> Sample =
    [
        new(Guid.NewGuid(), DesignOctaGridClient.VoronPrinterId, "Voron 2.4", "stealthburner.gcode", Now.AddMinutes(-40), null, null)
        {
            StartObserved = true,
            PrintDuration = TimeSpan.FromMinutes(38),
            Progress = 0.31,
            CurrentLayer = 62,
            LayersCount = 200,
            FilamentUsedMm = 2150,
            MaterialType = "ABS",
            Colors = ["1A1A1A"],
            PlannedDuration = TimeSpan.FromHours(2),
            PlannedFilamentGrams = 21.4,
        },
        new(Guid.NewGuid(), DesignOctaGridClient.BambuPrinterId, "Bambu Lab X1C", "benchy.gcode.3mf", Now.AddHours(-5), Now.AddHours(-4), PrintOutcome.Completed)
        {
            StartObserved = true,
            EndObserved = true,
            PrintDuration = TimeSpan.FromMinutes(52),
            PausedFor = TimeSpan.FromMinutes(8),
            Progress = 1,
            PrinterFileName = "benchy.gcode.3mf",
            MaterialType = "PLA",
            Colors = ["F5A623", "FFFFFF"],
            PlannedDuration = TimeSpan.FromMinutes(50),
            PlannedFilamentGrams = 15.2,
            FilamentUsedGrams = 15.2,
            FilamentUsedEstimated = true,
            StartedByOctaGrid = true,
            StartedPlate = 1,
        },
        new(Guid.NewGuid(), DesignOctaGridClient.VoronPrinterId, "Voron 2.4", "panel_clip.gcode", Now.AddHours(-9), Now.AddHours(-8.5), PrintOutcome.Failed)
        {
            StartObserved = true,
            EndObserved = true,
            PrintDuration = TimeSpan.FromMinutes(29),
            Progress = 0.62,
            CurrentLayer = 74,
            LayersCount = 120,
            FilamentUsedMm = 2610,
            FailureMessage = "Heater extruder not heating at expected rate",
            MaterialType = "ABS",
            Colors = ["C0392B"],
            PlannedDuration = TimeSpan.FromMinutes(48),
            PlannedFilamentGrams = 13,
            FilamentUsedGrams = 7.9,
            FilamentUsedEstimated = false,
        },
        new(Guid.NewGuid(), null, "Ender 3 (deleted)", "cube.gcode", Now.AddDays(-3), Now.AddDays(-3).AddHours(2), PrintOutcome.Cancelled)
        {
            StartObserved = false,
            EndObserved = false,
            Progress = 0.4,
        },
    ];

    private static readonly PrintStatisticsResponse Statistics = new(
        new PrintTotals(1, 1, 1, 0, TimeSpan.FromMinutes(81), 1, 2610, 1, 0.5)
        {
            MeasuredFilamentGrams = 7.9,
            EstimatedFilamentGrams = 15.2,
            JobsWithoutFilamentGrams = 1,
        },
        [
            new PrinterPrintStatistics(DesignOctaGridClient.BambuPrinterId, "Bambu Lab X1C", new PrintTotals(1, 0, 0, 0, TimeSpan.FromMinutes(52), 0, 0, 0, 1)),
            new PrinterPrintStatistics(null, "Ender 3 (deleted)", new PrintTotals(0, 0, 1, 0, TimeSpan.Zero, 1, 0, 0, null)),
            new PrinterPrintStatistics(DesignOctaGridClient.VoronPrinterId, "Voron 2.4", new PrintTotals(0, 1, 0, 0, TimeSpan.FromMinutes(29), 0, 2610, 1, 0)),
        ])
    {
        Materials =
        [
            new MaterialPrintStatistics("ABS", new PrintTotals(0, 1, 0, 0, TimeSpan.FromMinutes(29), 0, 2610, 1, 0) { MeasuredFilamentGrams = 7.9 }),
            new MaterialPrintStatistics("PLA", new PrintTotals(1, 0, 0, 0, TimeSpan.FromMinutes(52), 0, 0, 0, 1) { EstimatedFilamentGrams = 15.2 }),
            new MaterialPrintStatistics(null, new PrintTotals(0, 0, 1, 0, TimeSpan.Zero, 1, 0, 0, null)),
        ],
    };

    // Each client deletes from its own copy, so one designer or test does not empty another's history.
    private readonly List<PrintJobResponse> _jobs = [.. Sample];

    public Task<PrintHistoryPage> GetHistoryAsync(Guid workspaceId, GetPrintHistoryQuery query, CancellationToken cancellationToken) =>
        Task.FromResult(new PrintHistoryPage(_jobs.Take(query.Limit).ToList(), null));

    public Task<PrintStatisticsResponse> GetStatisticsAsync(Guid workspaceId, GetPrintStatisticsQuery query, CancellationToken cancellationToken) =>
        Task.FromResult(Statistics);

    // No sample job has a picture, so none is asked for.
    public Task<PrintThumbnail> GetPictureAsync(Guid pictureId, CancellationToken cancellationToken) =>
        Task.FromException<PrintThumbnail>(new NotFoundException("Print picture", pictureId));

    // Every design print is still on its printer, so a repeat goes straight to the start dialog.
    public Task<PrintRepeatPlan> GetRepeatPlanAsync(Guid jobId, CancellationToken cancellationToken) =>
        _jobs.FirstOrDefault(j => j.Id == jobId) is { } job
            ? Task.FromResult(new PrintRepeatPlan(job.Id, job.PrinterId, PrintRepeatSource.Printer)
            {
                FileName = job.PrinterFileName ?? job.FileName,
                Choices = new PrintStartChoices(job.StartedPlate),
            })
            : Task.FromException<PrintRepeatPlan>(new NotFoundException("Print job", jobId));

    public Task<PrintJobsDeleted> DeleteJobsAsync(Guid workspaceId, DeletePrintJobsRequest request, CancellationToken cancellationToken)
    {
        if (_jobs.Any(j => request.JobIds.Contains(j.Id) && j.Outcome is null))
        {
            return Task.FromException<PrintJobsDeleted>(new ValidationException(nameof(request.JobIds), "A print that is still running cannot be deleted."));
        }

        return Task.FromResult(new PrintJobsDeleted(_jobs.RemoveAll(j => request.JobIds.Contains(j.Id)), 0));
    }

    public Task<PrintJobsDeleted> ClearHistoryAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        var deleted = _jobs.RemoveAll(j => j.Outcome is not null);
        return Task.FromResult(new PrintJobsDeleted(deleted, _jobs.Count));
    }
}
