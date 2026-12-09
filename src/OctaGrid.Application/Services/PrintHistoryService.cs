using Microsoft.EntityFrameworkCore;
using OctaGrid.Application.Authorization;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Validation;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Application.Services;

/// <summary>
/// A workspace's print history and what it adds up to, read from its <see cref="PrintJob"/>s. Reading it needs
/// <see cref="Permission.View"/>. A job belongs to a time range by when it started.
/// </summary>
public sealed class PrintHistoryService
{
    private static readonly GetPrintHistoryQueryValidator HistoryValidator = new();
    private static readonly GetPrintStatisticsQueryValidator StatisticsValidator = new();

    private readonly WorkspaceAccess _access;
    private readonly OctaGridContext _context;
    private readonly IPrintPictureStore _pictures;

    public PrintHistoryService(OctaGridContext context, WorkspaceAccess access, IPrintPictureStore pictures)
    {
        _context = context;
        _access = access;
        _pictures = pictures;
    }

    /// <summary>A page of the workspace's print jobs, newest start first.</summary>
    /// <exception cref="ValidationException">The query is not accepted.</exception>
    public async Task<PrintHistoryPage> GetHistory(Guid userId, Guid workspaceId, GetPrintHistoryQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await _access.Require(userId, workspaceId, Permission.View, cancellationToken);
        HistoryValidator.ValidateOrThrow(query);

        var jobs = Jobs(workspaceId, query.PrinterIds, query.MaterialTypes, query.From, query.To);
        if (query.Outcomes is { Count: > 0 } outcomes)
        {
            var wanted = outcomes.Distinct().Select(o => (PrintJobOutcome?)ToOutcome(o)).ToList();
            jobs = jobs.Where(j => wanted.Contains(j.Outcome));
        }

        if (query.Cursor is { } value && PrintHistoryCursor.TryParse(value, out var after))
        {
            jobs = jobs.Where(j => j.StartedAt < after.StartedAt || (j.StartedAt == after.StartedAt && j.Id.CompareTo(after.Id) < 0));
        }

        // One more than the page, to tell whether another page follows.
        var found = await jobs
            .OrderByDescending(j => j.StartedAt)
            .ThenByDescending(j => j.Id)
            .Take(query.Limit + 1)
            .ToListAsync(cancellationToken);
        var page = found.Take(query.Limit).ToList();
        var names = await PrinterNames(workspaceId, page.Select(j => j.PrinterId), cancellationToken);

        var next = found.Count > query.Limit ? new PrintHistoryCursor(page[^1].StartedAt, page[^1].Id).ToString() : null;
        return new PrintHistoryPage(page.Select(j => ToResponse(j, names)).ToList(), next);
    }

    /// <summary>What the workspace's ended print jobs add up to, in all and per printer.</summary>
    /// <exception cref="ValidationException">The query is not accepted.</exception>
    public async Task<PrintStatisticsResponse> GetStatistics(
        Guid userId, Guid workspaceId, GetPrintStatisticsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await _access.Require(userId, workspaceId, Permission.View, cancellationToken);
        StatisticsValidator.ValidateOrThrow(query);

        // Added up in SQL, one row per printer, name, material and outcome, so what is loaded does not grow with the
        // history.
        var groups = await Jobs(workspaceId, query.PrinterIds, query.MaterialTypes, query.From, query.To)
            .Where(j => j.Outcome != null)
            .GroupBy(j => new { j.PrinterId, j.PrinterName, j.MaterialType, j.Outcome })
            .Select(g => new OutcomeGroup(
                g.Key.PrinterId,
                g.Key.PrinterName,
                g.Key.MaterialType,
                g.Key.Outcome!.Value,
                g.Count(),
                g.Sum(j => EF.Property<long?>(j, PrintJob.PrintDurationTicks)) ?? 0,
                g.Count(j => EF.Property<long?>(j, PrintJob.PrintDurationTicks) == null),
                g.Sum(j => j.FilamentUsedMm) ?? 0,
                g.Count(j => j.FilamentUsedMm != null),
                g.Sum(j => j.FilamentUsedEstimated == false ? j.FilamentUsedGrams : 0) ?? 0,
                g.Sum(j => j.FilamentUsedEstimated == true ? j.FilamentUsedGrams : 0) ?? 0,
                g.Count(j => j.FilamentUsedGrams == null)))
            .ToListAsync(cancellationToken);
        var names = await PrinterNames(workspaceId, groups.Select(r => r.PrinterId), cancellationToken);

        var printers = groups
            .GroupBy(r => (r.PrinterId, Name: r.PrinterId is { } id && names.TryGetValue(id, out var name) ? name : r.PrinterName))
            .Select(g => new PrinterPrintStatistics(g.Key.PrinterId, g.Key.Name, Totals(g)))
            // Ordinal, so every host returns the same order; sorting for display, by the user's culture, is the client's.
            .OrderBy(p => p.PrinterName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.PrinterName, StringComparer.Ordinal)
            .ThenBy(p => p.PrinterId is null)
            .ThenBy(p => p.PrinterId)
            .ToList();
        var materials = groups
            .GroupBy(r => r.MaterialType)
            .Select(g => new MaterialPrintStatistics(g.Key, Totals(g)))
            .OrderBy(m => m.MaterialType is null)
            .ThenBy(m => m.MaterialType, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.MaterialType, StringComparer.Ordinal)
            .ToList();
        return new PrintStatisticsResponse(Totals(groups), printers) { Materials = materials };
    }

    /// <summary>The picture a print job shows, by its <see cref="PrintJobResponse.PictureId"/>.</summary>
    /// <exception cref="NotFoundException">There is no such picture.</exception>
    /// <exception cref="StorageUnavailableException">The picture could not be read.</exception>
    public async Task<PrintThumbnail> GetPicture(Guid userId, Guid pictureId, CancellationToken cancellationToken)
    {
        var picture = await _context.PrintPictures.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pictureId, cancellationToken)
            ?? throw new NotFoundException(nameof(PrintPicture), pictureId);
        await _access.Require(userId, picture.WorkspaceId, Permission.View, cancellationToken);

        return new PrintThumbnail(picture.ContentType, await _pictures.ReadAsync(picture.WorkspaceId, picture.Id, cancellationToken));
    }

    private IQueryable<PrintJob> Jobs(
        Guid workspaceId, IReadOnlyList<Guid>? printerIds, IReadOnlyList<string>? materialTypes, DateTimeOffset? from, DateTimeOffset? to)
    {
        var jobs = _context.PrintJobs.AsNoTracking().Where(j => j.WorkspaceId == workspaceId);
        if (printerIds is { Count: > 0 })
        {
            var ids = printerIds.Distinct().Select(id => (Guid?)id).ToList();
            jobs = jobs.Where(j => ids.Contains(j.PrinterId));
        }

        if (materialTypes is { Count: > 0 })
        {
            var materials = materialTypes.Distinct(StringComparer.Ordinal).ToList();
            jobs = jobs.Where(j => j.MaterialType != null && materials.Contains(j.MaterialType));
        }

        if (from is { } start)
        {
            jobs = jobs.Where(j => j.StartedAt >= start);
        }

        if (to is { } end)
        {
            jobs = jobs.Where(j => j.StartedAt < end);
        }

        return jobs;
    }

    // A live printer's jobs show its current name, so a rename reaches its old jobs; the name a job keeps is for when
    // its printer is gone.
    private async Task<Dictionary<Guid, string>> PrinterNames(Guid workspaceId, IEnumerable<Guid?> printerIds, CancellationToken cancellationToken)
    {
        var ids = printerIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        return await _context.Printers
            .AsNoTracking()
            .Where(p => p.WorkspaceId == workspaceId && ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken);
    }

    private static PrintTotals Totals(IEnumerable<OutcomeGroup> groups)
    {
        var list = groups.ToList();
        int Jobs(PrintJobOutcome outcome) => list.Where(g => g.Outcome == outcome).Sum(g => g.Jobs);

        var completed = Jobs(PrintJobOutcome.Completed);
        var failed = Jobs(PrintJobOutcome.Failed);
        double? successRate = completed + failed > 0 ? (double)completed / (completed + failed) : null;
        return new PrintTotals(
            completed,
            failed,
            Jobs(PrintJobOutcome.Cancelled),
            Jobs(PrintJobOutcome.Unknown),
            TimeSpan.FromTicks(list.Sum(g => g.PrintTicks)),
            list.Sum(g => g.JobsWithoutPrintTime),
            list.Sum(g => g.FilamentUsedMm),
            list.Sum(g => g.JobsWithFilament),
            successRate)
        {
            MeasuredFilamentGrams = list.Sum(g => g.MeasuredFilamentGrams),
            EstimatedFilamentGrams = list.Sum(g => g.EstimatedFilamentGrams),
            JobsWithoutFilamentGrams = list.Sum(g => g.JobsWithoutFilamentGrams),
        };
    }

    private static PrintJobResponse ToResponse(PrintJob job, IReadOnlyDictionary<Guid, string> names) =>
        new(
            job.Id,
            job.PrinterId,
            job.PrinterId is { } id && names.TryGetValue(id, out var name) ? name : job.PrinterName,
            job.FileName,
            job.StartedAt,
            job.EndedAt,
            job.Outcome is { } outcome ? ToOutcome(outcome) : null)
        {
            StartObserved = job.StartObserved,
            StartedAtFromElapsed = job.StartedAtFromElapsed,
            EndObserved = job.EndObserved,
            PrintDuration = job.PrintDuration,
            PausedFor = job.PausedFor,
            Progress = job.Progress,
            CurrentLayer = job.CurrentLayer,
            LayersCount = job.LayersCount,
            FilamentUsedMm = job.FilamentUsedMm,
            FailureMessage = job.FailureMessage,
            PictureId = job.PictureId,
            PrinterFileName = job.PrinterFileName,
            MaterialType = job.MaterialType,
            Colors = job.Colors,
            PlannedDuration = job.PlannedDuration,
            PlannedFilamentGrams = job.PlannedFilamentGrams,
            FilamentUsedGrams = job.FilamentUsedGrams,
            FilamentUsedEstimated = job.FilamentUsedEstimated,
            StartedByOctaGrid = job.StartedByOctaGrid,
            StartedPlate = job.StartedPlate,
            StartOptions = job.StartOptions,
            LibraryFileId = job.LibraryFileId,
            LibraryFileSha256 = job.LibraryFileSha256,
        };

    private static PrintOutcome ToOutcome(PrintJobOutcome outcome) => outcome switch
    {
        PrintJobOutcome.Completed => PrintOutcome.Completed,
        PrintJobOutcome.Failed => PrintOutcome.Failed,
        PrintJobOutcome.Cancelled => PrintOutcome.Cancelled,
        _ => PrintOutcome.Unknown,
    };

    private static PrintJobOutcome ToOutcome(PrintOutcome outcome) => outcome switch
    {
        PrintOutcome.Completed => PrintJobOutcome.Completed,
        PrintOutcome.Failed => PrintJobOutcome.Failed,
        PrintOutcome.Cancelled => PrintJobOutcome.Cancelled,
        _ => PrintJobOutcome.Unknown,
    };

    private sealed record OutcomeGroup(
        Guid? PrinterId,
        string PrinterName,
        string? MaterialType,
        PrintJobOutcome Outcome,
        int Jobs,
        long PrintTicks,
        int JobsWithoutPrintTime,
        double FilamentUsedMm,
        int JobsWithFilament,
        double MeasuredFilamentGrams,
        double EstimatedFilamentGrams,
        int JobsWithoutFilamentGrams);
}
