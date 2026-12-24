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
/// <see cref="Permission.View"/>, deleting from it <see cref="Permission.ManagePrintHistory"/>. A job belongs to a time
/// range by when it started.
/// </summary>
public sealed class PrintHistoryService
{
    private static readonly GetPrintHistoryQueryValidator HistoryValidator = new();
    private static readonly GetPrintStatisticsQueryValidator StatisticsValidator = new();
    private static readonly DeletePrintJobsRequestValidator DeleteValidator = new();

    // A capture takes a picture just before its job shows it, so a picture taken this recently is left for the job
    // about to show it, even when no job shows it yet; PrintPictureExpiry removes it later if none does.
    private static readonly TimeSpan RecentlyTaken = TimeSpan.FromMinutes(1);

    private const int ClearBatchSize = 500;

    private readonly WorkspaceAccess _access;
    private readonly OctaGridContext _context;
    private readonly IPrintPictureStore _pictures;
    private readonly PrinterCommandsService _printers;
    private readonly TimeProvider _time;

    public PrintHistoryService(
        OctaGridContext context, WorkspaceAccess access, IPrintPictureStore pictures, PrinterCommandsService printers, TimeProvider? time = null)
    {
        _context = context;
        _access = access;
        _pictures = pictures;
        _printers = printers;
        _time = time ?? TimeProvider.System;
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

    /// <summary>
    /// Where the file of a past print is, to print it again on the same printer. Needs
    /// <see cref="Permission.ControlPrint"/>; the library is searched only for a user who may also
    /// <see cref="Permission.ManageFiles"/>, who is the one who can send a library file to the printer. A print that
    /// cannot be repeated now is answered with the reason, not an exception.
    /// </summary>
    /// <exception cref="NotFoundException">There is no such print job.</exception>
    public async Task<PrintRepeatPlan> GetRepeatPlan(Guid userId, Guid jobId, CancellationToken cancellationToken)
    {
        var job = await _context.PrintJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken)
            ?? throw new NotFoundException(nameof(PrintJob), jobId);
        await _access.Require(userId, job.WorkspaceId, Permission.ControlPrint, cancellationToken);

        var plan = new PrintRepeatPlan(job.Id, job.PrinterId, PrintRepeatSource.None)
        {
            Choices = new PrintStartChoices(job.StartedPlate, job.StartOptions.Count > 0 ? new Dictionary<string, string>(job.StartOptions) : null),
        };
        if (job.PrinterId is not { } printerId
            || await _context.Printers.AsNoTracking().Where(p => p.Id == printerId).Select(p => new { p.Status!.State, HasAgent = p.AgentId != null }).FirstOrDefaultAsync(cancellationToken)
                is not { } printer)
        {
            return plan with { Unavailable = PrintRepeatUnavailable.PrinterDeleted };
        }

        if (NotReady(printer.State) is { } busy)
        {
            return plan with { Unavailable = busy };
        }

        IReadOnlyList<PrintMetadata> files;
        try
        {
            files = await _printers.GetFiles(userId, printerId, cancellationToken);
        }
        catch (Exception ex) when (ex is AgentUnavailableException or AgentTimeoutException or NotFoundException)
        {
            // An agent that cannot be reached or does not answer, or a printer whose session is not running.
            return plan with { Unavailable = PrintRepeatUnavailable.PrinterOffline };
        }
        catch (ValidationException)
        {
            // A printer without an agent is offline; the agent refuses a listing only for a connector without storage.
            return plan with { Unavailable = printer.HasAgent ? PrintRepeatUnavailable.NoFileStorage : PrintRepeatUnavailable.PrinterOffline };
        }

        var onPrinter = OnPrinter(job, files);
        if (onPrinter is not null && SameFile(job, onPrinter))
        {
            return plan with { Source = PrintRepeatSource.Printer, FileName = onPrinter.FileName };
        }

        var permissions = await _access.GetPermissions(userId, job.WorkspaceId, cancellationToken);
        var library = permissions.Contains(Permission.ManageFiles)
            ? _context.LibraryFiles.AsNoTracking().Where(f => f.WorkspaceId == job.WorkspaceId)
            : null;
        if (library is not null && await SentFrom(library, job, cancellationToken) is { } sent)
        {
            return plan with
            {
                Source = sent.Source,
                FileName = sent.File.Name,
                LibraryFileId = sent.File.Id,
                ReplacesPrinterFile = files.Any(f => string.Equals(f.FileName, sent.File.Name, StringComparison.Ordinal)),
            };
        }

        if (onPrinter is not null)
        {
            return plan with { Source = PrintRepeatSource.ChangedOnPrinter, FileName = onPrinter.FileName };
        }

        if (library is not null && await SameName(library, job, cancellationToken) is { } named)
        {
            return plan with
            {
                Source = PrintRepeatSource.SameNameInLibrary,
                FileName = named.Name,
                LibraryFileId = named.Id,
                ReplacesPrinterFile = files.Any(f => string.Equals(f.FileName, named.Name, StringComparison.Ordinal)),
            };
        }

        return plan with { Unavailable = PrintRepeatUnavailable.FileNotFound };
    }

    /// <summary>
    /// Deletes print jobs from the workspace's history, with the pictures no other job shows; their images are deleted
    /// once the removal is saved. Ids that are not of the workspace's jobs are passed over.
    /// </summary>
    /// <exception cref="ValidationException">
    /// The request is not accepted, or names a job whose print still runs; nothing is deleted.
    /// </exception>
    /// <returns>How many jobs were deleted.</returns>
    /// <exception cref="ConflictException">A job or picture changed meanwhile; nothing is deleted.</exception>
    public async Task<PrintJobsDeleted> DeleteJobs(Guid userId, Guid workspaceId, DeletePrintJobsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _access.Require(userId, workspaceId, Permission.ManagePrintHistory, cancellationToken);
        DeleteValidator.ValidateOrThrow(request);

        var ids = request.JobIds.Distinct().ToList();
        var jobs = await _context.PrintJobs
            .Where(j => j.WorkspaceId == workspaceId && ids.Contains(j.Id))
            .ToListAsync(cancellationToken);
        if (jobs.Any(j => j.IsRunning))
        {
            throw new ValidationException(nameof(DeletePrintJobsRequest.JobIds), "A print that is still running cannot be deleted. Delete it once it ends.");
        }

        await RemoveAsync(workspaceId, jobs, cancellationToken);
        return new PrintJobsDeleted(jobs.Count, 0);
    }

    /// <summary>
    /// Deletes every ended print job of the workspace, whatever the history page filters, with the pictures no job
    /// shows any more. Jobs whose print still runs are kept. It deletes in batches, each saved on its own: one that
    /// fails leaves the batches before it deleted, and clearing again finishes the rest.
    /// </summary>
    /// <exception cref="ConflictException">A job or picture changed meanwhile.</exception>
    public async Task<PrintJobsDeleted> ClearHistory(Guid userId, Guid workspaceId, CancellationToken cancellationToken)
    {
        await _access.Require(userId, workspaceId, Permission.ManagePrintHistory, cancellationToken);

        var deleted = 0;
        while (true)
        {
            var jobs = await _context.PrintJobs
                .Where(j => j.WorkspaceId == workspaceId && j.Outcome != null)
                .OrderBy(j => j.Id)
                .Take(ClearBatchSize)
                .ToListAsync(cancellationToken);
            if (jobs.Count == 0)
            {
                break;
            }

            await RemoveAsync(workspaceId, jobs, cancellationToken);
            deleted += jobs.Count;
        }

        var running = await _context.PrintJobs.CountAsync(j => j.WorkspaceId == workspaceId && j.Outcome == null, cancellationToken);
        return new PrintJobsDeleted(deleted, running);
    }

    // Removes ended jobs and, in the same save, the pictures they showed that no other job shows.
    private async Task RemoveAsync(Guid workspaceId, List<PrintJob> jobs, CancellationToken cancellationToken)
    {
        if (jobs.Count == 0)
        {
            return;
        }

        var jobIds = jobs.Select(j => j.Id).ToList();
        var pictureIds = jobs.Select(j => j.PictureId).OfType<Guid>().Distinct().ToList();
        var takenBefore = _time.GetUtcNow() - RecentlyTaken;
        // A capture that takes one of these pictures after it was read here rotates its version, so this save conflicts.
        var pictures = pictureIds.Count == 0
            ? []
            : await _context.PrintPictures
                .Where(p => p.WorkspaceId == workspaceId && pictureIds.Contains(p.Id) && p.LastTakenAt < takenBefore
                    && !_context.PrintJobs.Any(j => j.PictureId == p.Id && !jobIds.Contains(j.Id)))
                .ToListAsync(cancellationToken);

        foreach (var job in jobs)
        {
            job.MarkRemoved();
        }

        foreach (var picture in pictures)
        {
            picture.MarkRemoved();
        }

        _context.PrintJobs.RemoveRange(jobs);
        _context.PrintPictures.RemoveRange(pictures);
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _context.ChangeTracker.Clear();
        }
    }

    // The state kept from the printer's last report; the agent is asked only once that says the printer is free.
    private static PrintRepeatUnavailable? NotReady(UniversalPrinterState? state) => state switch
    {
        UniversalPrinterState.Idle or UniversalPrinterState.Completed or UniversalPrinterState.Cancelled or UniversalPrinterState.Failed => null,
        UniversalPrinterState.Preparing or UniversalPrinterState.Printing or UniversalPrinterState.Paused => PrintRepeatUnavailable.PrinterBusy,
        UniversalPrinterState.Error => PrintRepeatUnavailable.PrinterError,
        _ => PrintRepeatUnavailable.PrinterOffline,
    };

    // The printer's file of the job's name: the name its details were read under, else the name the printer reported,
    // which for a Bambu project leaves out the extension.
    private static PrintMetadata? OnPrinter(PrintJob job, IReadOnlyList<PrintMetadata> files) =>
        job.PrinterFileName is { } name
            ? files.FirstOrDefault(f => string.Equals(f.FileName, name, StringComparison.Ordinal))
            : job.FileName is { } jobName
                ? files.FirstOrDefault(f => PrintFileNames.IsJobOf(f.FileName, jobName))
                : null;

    // A file only counts as the one printed when both its size and time were recorded and still match; a name alone
    // cannot tell it from a new file saved under the same name.
    private static bool SameFile(PrintJob job, PrintMetadata file) =>
        job.FileSize is { } size && size == file.FileSize
        && job.FileModifiedAt is { } modified && file.ModifiedAt is { } now && modified == now;

    private static async Task<(LibraryFile File, PrintRepeatSource Source)?> SentFrom(
        IQueryable<LibraryFile> library, PrintJob job, CancellationToken cancellationToken)
    {
        if (job.LibraryFileId is { } id && await library.FirstOrDefaultAsync(f => f.Id == id, cancellationToken) is { } file)
        {
            return (file, PrintRepeatSource.LibraryFile);
        }

        if (job.LibraryFileSha256 is { } sha256
            && await library.Where(f => f.Sha256 == sha256).OrderBy(f => f.Id).FirstOrDefaultAsync(cancellationToken) is { } same)
        {
            return (same, PrintRepeatSource.SameContentInLibrary);
        }

        return null;
    }

    private static async Task<LibraryFile?> SameName(IQueryable<LibraryFile> library, PrintJob job, CancellationToken cancellationToken)
    {
        if ((job.PrinterFileName ?? job.FileName) is not { } name)
        {
            return null;
        }

        var normalized = LibraryFile.Normalize(name);
        return await library.Where(f => f.NormalizedName == normalized).OrderBy(f => f.Id).FirstOrDefaultAsync(cancellationToken);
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

    private static PrintJobResponse ToResponse(PrintJob job, Dictionary<Guid, string> names) =>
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
