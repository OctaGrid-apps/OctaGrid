using OctaGrid.Data.Events;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Data.Models;

/// <summary>
/// One print on one printer, from when the printer started printing a file to when it reported an end state.
/// An aggregate of its own: it refers to its printer by id and changes only through <see cref="Start"/>,
/// <see cref="Follow"/> and <see cref="Finish"/>, which raise the matching <see cref="DomainEvent"/>s. Once ended, it
/// can be removed from the history (<see cref="MarkRemoved"/>).
/// </summary>
public sealed class PrintJob : Entity
{
    private static readonly System.Buffers.SearchValues<char> HexDigits = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    /// <summary>The longest <see cref="FailureMessage"/> kept; a longer one is cut.</summary>
    public const int MaxFailureMessageLength = 500;

    // How much later than the running job's start a print found after a gap may have started and still be that job:
    // the start worked out from the printer's elapsed time moves by the agent's and the printer's timing.
    private static readonly TimeSpan SameStartTolerance = TimeSpan.FromMinutes(5);

    // The longest time a value from a printer may stand for; anything longer is a bad report.
    private static readonly TimeSpan MaxReportedDuration = TimeSpan.FromDays(60);

    // About 3 kg of 1.75 mm PLA: far more than one print uses.
    private const double MaxFilamentUsedMm = 1_000_000;

    private const int MaxLayers = 1_000_000;

    /// <summary>The longest <see cref="FileName"/> and <see cref="PrinterFileName"/> kept.</summary>
    public const int MaxFileNameLength = 512;

    /// <summary>The longest <see cref="MaterialType"/> kept; a longer one is left out.</summary>
    public const int MaxMaterialTypeLength = 100;

    /// <summary>The most <see cref="Colors"/> kept.</summary>
    public const int MaxColors = 16;

    // 10 kg: far more than one print uses.
    private const double MaxFilamentGrams = 10_000;

    // For EF.
    private PrintJob()
    {
    }

    public Guid WorkspaceId { get; private set; }

    /// <summary>The printer that printed it; null once that printer has been deleted, so its history stays.</summary>
    public Guid? PrinterId { get; private set; }

    /// <summary>The name the printer had when the job started, shown once the printer is gone.</summary>
    public string PrinterName { get; private set; } = string.Empty;

    public string? FileName { get; private set; }

    /// <summary>
    /// When the print started. Worked out from the printer's elapsed time when the start was not seen and the printer
    /// reports it; otherwise, for a start not seen, when the agent first saw the print.
    /// </summary>
    public DateTimeOffset StartedAt { get; private set; }

    /// <summary>False when the agent first saw the print already running, so the start was not seen.</summary>
    public bool StartObserved { get; private set; }

    /// <summary>
    /// True when the start was not seen and <see cref="StartedAt"/> was worked out from the printer's elapsed time;
    /// false when the start was seen, or when <see cref="StartedAt"/> is only when the agent first saw the print.
    /// </summary>
    public bool StartedAtFromElapsed { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary>
    /// Whether the agent saw the print end; null while it runs. False when it ended while nothing watched the printer,
    /// so <see cref="EndedAt"/> is worked out or is when the agent next saw the printer.
    /// </summary>
    public bool? EndObserved { get; private set; }

    /// <summary>How the job ended; null while it runs.</summary>
    public PrintJobOutcome? Outcome { get; private set; }

    /// <summary>How long the job was paused, as far as the agent saw its pauses.</summary>
    public TimeSpan PausedFor { get; private set; }

    /// <summary>When the pause the job is in began; null when it is not paused.</summary>
    public DateTimeOffset? PausedSince { get; private set; }

    /// <summary>
    /// How long the job printed, without its pauses: the last time the printer reported. A job whose printer never
    /// reported it gets, when it ends, the time from start to end less <see cref="PausedFor"/>, or null when its start
    /// or its end was not seen.
    /// </summary>
    public TimeSpan? PrintDuration
    {
        get => _printDurationTicks is { } ticks ? TimeSpan.FromTicks(ticks) : null;
        private set => _printDurationTicks = value?.Ticks;
    }

    /// <summary>
    /// The model property <see cref="PrintDuration"/> is stored under, as ticks: queries that add durations up use it
    /// with <c>EF.Property&lt;long?&gt;</c>, because EF cannot sum a <see cref="TimeSpan"/>.
    /// </summary>
    public const string PrintDurationTicks = nameof(_printDurationTicks);

    private long? _printDurationTicks;

    /// <summary>The <see cref="PrintPicture"/> of what it printed; null until one is captured, or when none could be.</summary>
    public Guid? PictureId { get; private set; }

    /// <summary>How far the job got, from 0 to 1, as last reported.</summary>
    public double? Progress { get; private set; }

    public int? CurrentLayer { get; private set; }

    public int? LayersCount { get; private set; }

    /// <summary>The filament the job used, in millimetres of filament, as the printer last reported it.</summary>
    public double? FilamentUsedMm { get; private set; }

    /// <summary>Why the job failed, as the printer explained it.</summary>
    public string? FailureMessage { get; private set; }

    /// <summary>Whether OctaGrid started the print; the start's values below are set only then.</summary>
    public bool StartedByOctaGrid { get; private set; }

    public Guid? StartedByUserId { get; private set; }

    /// <summary>The plate started, when OctaGrid started the print and the start named one.</summary>
    public int? StartedPlate { get; private set; }

    /// <summary>The start options chosen, by key, when OctaGrid started the print; otherwise empty.</summary>
    public IReadOnlyDictionary<string, string> StartOptions { get; private set; } = new Dictionary<string, string>();

    /// <summary>
    /// The library file the printed file was sent from. Cleared when the file's details show another size than the
    /// printer's file had after the send, as when something else was put under the same name since; and when the
    /// library file is deleted.
    /// </summary>
    public Guid? LibraryFileId { get; private set; }

    /// <summary>The library file's content hash as it was when it was sent, kept after the library file is deleted.</summary>
    public string? LibraryFileSha256 { get; private set; }

    /// <summary>The size the printer's file had just after the library file was sent (<see cref="LibraryFileCopy.SizeBytes"/>).</summary>
    public long? LibraryFileSize { get; private set; }

    /// <summary>Whether the file's details were asked for and recorded, even when the printer had none.</summary>
    public bool FileDetailsRecorded { get; private set; }

    /// <summary>
    /// The printed file's name on the printer, as its details were read; it can differ from <see cref="FileName"/>, which
    /// is what the printer reported, such as a Bambu project name without its extension.
    /// </summary>
    public string? PrinterFileName { get; private set; }

    /// <summary>The size of the printed file on the printer, in bytes, as it was when its details were read.</summary>
    public long? FileSize { get; private set; }

    /// <summary>When the printed file was last written, as it was when its details were read.</summary>
    public DateTimeOffset? FileModifiedAt { get; private set; }

    /// <summary>How long the slicer expected the print to take.</summary>
    public TimeSpan? PlannedDuration { get; private set; }

    /// <summary>How much filament the slicer expected the print to use, in grams.</summary>
    public double? PlannedFilamentGrams { get; private set; }

    /// <summary>How much filament the slicer expected the print to use, in millimetres of filament.</summary>
    public double? PlannedFilamentMm { get; private set; }

    /// <summary>The filament types, for example "PLA, PETG".</summary>
    public string? MaterialType { get; private set; }

    /// <summary>The filaments' colours as six upper-case hex digits (RRGGBB); empty when not known.</summary>
    public IReadOnlyList<string> Colors => string.IsNullOrEmpty(_colors) ? [] : _colors.Split(',');

    /// <summary>The model property <see cref="Colors"/> is stored under, joined by commas.</summary>
    public const string ColorsField = nameof(_colors);

    private string? _colors;

    /// <summary>
    /// The filament the job used, in grams; worked out when it ends, null while it runs or when nothing to work it out
    /// from is known. See <see cref="FilamentUsedEstimated"/>.
    /// </summary>
    public double? FilamentUsedGrams { get; private set; }

    /// <summary>
    /// Null when <see cref="FilamentUsedGrams"/> is. False when it is the length the printer measured, weighed with the
    /// file's own grams per millimetre; true when it is the planned weight times how far the job got.
    /// </summary>
    public bool? FilamentUsedEstimated { get; private set; }

    public bool IsRunning => Outcome is null;

    /// <summary>Starts a job on a printer that has none running, as seen from its start.</summary>
    public static PrintJob Start(Guid workspaceId, Guid printerId, string printerName, string? fileName, DateTimeOffset startedAt) =>
        Start(workspaceId, printerId, printerName, fileName, startedAt, startObserved: true, startedAtFromElapsed: false);

    // A start not seen is worked out from the printer's elapsed time when it reports it, else it is when it was seen.
    private static PrintJob StartUnseen(
        Guid workspaceId, Guid printerId, string printerName, PrinterObservation observation)
    {
        var fromElapsed = StartFromElapsed(observation);
        return Start(
            workspaceId,
            printerId,
            printerName,
            observation.FileName,
            fromElapsed ?? observation.At,
            startObserved: false,
            startedAtFromElapsed: fromElapsed is not null);
    }

    private static PrintJob Start(
        Guid workspaceId,
        Guid printerId,
        string printerName,
        string? fileName,
        DateTimeOffset startedAt,
        bool startObserved,
        bool startedAtFromElapsed)
    {
        var job = new PrintJob
        {
            // Set here, not on save, because the event carries it.
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspaceId,
            PrinterId = printerId,
            PrinterName = printerName,
            FileName = string.IsNullOrEmpty(fileName) ? null : fileName,
            StartedAt = startedAt,
            StartObserved = startObserved,
            StartedAtFromElapsed = startedAtFromElapsed,
        };
        job.Raise(new PrintJobStarted(job.Id, workspaceId, printerId, job.FileName) { OccurredAt = startedAt });
        return job;
    }

    /// <summary>
    /// Applies what the agent saw of the printer to the job it runs (<paramref name="running"/>, or null when it runs
    /// none) and returns the job that is new, if the observation started one.
    /// </summary>
    /// <remarks>
    /// Printing or paused starts a job. An end state (completed, failed, cancelled, or a printer fault) ends it;
    /// going idle, or printing another file, ends it as <see cref="PrintJobOutcome.Unknown"/>. Offline, connecting
    /// and preparing change nothing: a printer that drops off the network mid-print is usually still printing.
    /// After a gap (<see cref="PrinterObservation.FollowsGap"/>) a print may have started or ended unseen: its start
    /// and end are then marked as not observed, and worked out from the printer's elapsed time where it reports it.
    /// An end state for another file than the running job's ends that job as unknown and returns a job for the other
    /// file, already ended with the reported outcome. What a gap hides beyond the printer's last print is lost: prints
    /// before it, and a print that ran entirely in the gap while no job was running, are not recorded, because a later
    /// sighting of the same end state could not tell it had been recorded already.
    /// </remarks>
    public static PrintJob? Follow(
        PrintJob? running, Guid workspaceId, Guid printerId, string printerName, PrinterObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);
        if (running is not null && !running.IsRunning)
        {
            throw new ArgumentException("The job has already ended.", nameof(running));
        }

        if (OutcomeOf(observation.State) is { } outcome)
        {
            if (running is null)
            {
                return null;
            }

            if (outcome == PrintJobOutcome.Unknown || !running.IsOtherFile(observation.FileName))
            {
                running.End(outcome, observation);
                return null;
            }

            // The printer shows another file ended: the running job ended unseen before that one started, and that
            // one is recorded with its outcome.
            var other = StartUnseen(workspaceId, printerId, printerName, observation);
            running.Finish(PrintJobOutcome.Unknown, other.StartedAt, endObserved: false);
            other.End(outcome, observation);
            return other;
        }

        if (observation.State is not (UniversalPrinterState.Printing or UniversalPrinterState.Paused))
        {
            return null;
        }

        if (running is not null)
        {
            if (running.IsAnotherPrint(observation, out var anotherStartedAt))
            {
                running.Finish(PrintJobOutcome.Unknown, anotherStartedAt ?? observation.At, endObserved: !observation.FollowsGap);
            }
            else
            {
                if (!observation.IsOutdated)
                {
                    running.Observe(observation);
                }

                return null;
            }
        }

        var started = observation.FollowsGap
            ? StartUnseen(workspaceId, printerId, printerName, observation)
            : Start(workspaceId, printerId, printerName, observation.FileName, observation.At);
        started.Observe(observation);
        return started;
    }

    /// <summary>Shows <paramref name="picture"/> as the picture of what the job printed.</summary>
    /// <exception cref="ArgumentException">The picture belongs to another workspace.</exception>
    public void ShowPicture(PrintPicture picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        if (picture.WorkspaceId != WorkspaceId)
        {
            throw new ArgumentException("The picture belongs to another workspace.", nameof(picture));
        }

        ShowPicture(picture.Id);
    }

    /// <summary>Takes what OctaGrid's start command chose, for the job that start began (<see cref="PrintStart.Began"/>).</summary>
    public void TakeStart(PrintStart start)
    {
        StartedByOctaGrid = true;
        StartedByUserId = start.UserId;
        StartedPlate = start.Plate;
        StartOptions = new Dictionary<string, string>(start.Options);
        LibraryFileId = start.LibraryFileId;
        LibraryFileSha256 = start.LibraryFileSha256;
        LibraryFileSize = start.LibraryFileSize;
    }

    /// <summary>
    /// Records what the job's file says about the print, read after the job started; values out of bounds are left
    /// out. A job that has ended gets its filament use worked out again.
    /// </summary>
    /// <param name="details">The details, or null when the printer had none for the file.</param>
    public void RecordFileDetails(PrintFileDetails? details)
    {
        FileDetailsRecorded = true;
        if (details is not null)
        {
            PrinterFileName = details.FileName is { Length: > 0 and <= MaxFileNameLength } name ? name : null;
            FileSize = details.FileSize >= 0 ? details.FileSize : null;
            if (LibraryFileSize is { } sent && FileSize is { } found && sent != found)
            {
                LibraryFileId = null;
                LibraryFileSha256 = null;
                LibraryFileSize = null;
            }

            FileModifiedAt = details.ModifiedAt;
            PlannedDuration = Bounded(details.PlannedDuration);
            PlannedFilamentGrams = Positive(details.PlannedFilamentGrams, MaxFilamentGrams);
            PlannedFilamentMm = Positive(details.PlannedFilamentMm, MaxFilamentUsedMm);
            MaterialType = details.MaterialType?.Trim() is { Length: > 0 and <= MaxMaterialTypeLength } material ? material : null;
            var colors = details.Colors.Where(IsColor).Select(c => c.ToUpperInvariant()).Take(MaxColors).ToList();
            _colors = colors.Count > 0 ? string.Join(',', colors) : null;
        }

        if (!IsRunning)
        {
            WeighFilament();
        }

        Raise(new PrintJobDetailsRecorded(Id, WorkspaceId, PrinterId));
    }

    /// <summary>Records that the job is removed from the history; the caller removes it in the same save.</summary>
    /// <exception cref="InvalidOperationException">
    /// The job still runs: its printer's next report would start it again as a print whose start was not seen.
    /// </exception>
    public void MarkRemoved()
    {
        if (IsRunning)
        {
            throw new InvalidOperationException($"Print job {Id} is still running.");
        }

        Raise(new PrintJobDeleted(Id, WorkspaceId, PrinterId));
    }

    /// <summary>Stops showing a picture, as when the history keeps pictures for a limited time.</summary>
    public void ForgetPicture() => ShowPicture(pictureId: null);

    private void ShowPicture(Guid? pictureId)
    {
        if (PictureId != pictureId)
        {
            PictureId = pictureId;
            Raise(new PrintJobPictureChanged(Id, WorkspaceId, pictureId, PrinterId));
        }
    }

    /// <summary>Ends a running job.</summary>
    /// <param name="outcome">How it ended.</param>
    /// <param name="endedAt">When it ended; a time before the start ends it at the start.</param>
    /// <param name="endObserved">False when the end was not seen and <paramref name="endedAt"/> is only the best known.</param>
    /// <exception cref="InvalidOperationException">The job has already ended.</exception>
    public void Finish(PrintJobOutcome outcome, DateTimeOffset endedAt, bool endObserved = true) =>
        Finish(outcome, endedAt, endObserved, reportedPrintDuration: null);

    private void Finish(PrintJobOutcome outcome, DateTimeOffset endedAt, bool endObserved, TimeSpan? reportedPrintDuration)
    {
        if (!IsRunning)
        {
            throw new InvalidOperationException($"Print job {Id} has already ended.");
        }

        var end = endedAt < StartedAt ? StartedAt : endedAt;
        EndPause(end);
        Outcome = outcome;
        EndedAt = end;
        EndObserved = endObserved;
        // Time from start to end is only worth estimating when both were seen: a start or end found after a gap is when
        // the printer was next seen, which can be days off.
        PrintDuration = reportedPrintDuration ?? PrintDuration ??
            (StartObserved && endObserved ? Clamp(end - StartedAt - PausedFor) : null);
        WeighFilament();
        Raise(new PrintJobFinished(Id, WorkspaceId, PrinterId, FileName, outcome, StartedAt)
        {
            OccurredAt = end,
            PrintDuration = PrintDuration,
            FilamentUsedMm = FilamentUsedMm,
        });
    }

    private void End(PrintJobOutcome outcome, PrinterObservation observation)
    {
        // Idle says nothing about the print: Klipper resets its print figures on the way, so they are not taken.
        if (outcome == PrintJobOutcome.Unknown)
        {
            Finish(PrintJobOutcome.Unknown, observation.At, endObserved: !observation.FollowsGap);
            return;
        }

        Measure(observation);
        var endedAt = observation.At;
        // Start plus the printer's total is the end only when the start is the real one, not when the print was first seen.
        if (observation.FollowsGap && (StartObserved || StartedAtFromElapsed) &&
            Bounded(observation.TotalDuration) is { } total && StartedAt + total < endedAt)
        {
            endedAt = StartedAt + total;
        }

        Finish(outcome, endedAt, endObserved: !observation.FollowsGap, Bounded(observation.PrintDuration));
    }

    // Another file, or after a gap the same file started again: the printer's elapsed time puts its start clearly after
    // this job's. Then the start of the other print is returned when known, as the latest this job can have ended.
    private bool IsAnotherPrint(PrinterObservation observation, out DateTimeOffset? anotherStartedAt)
    {
        anotherStartedAt = null;
        if (IsOtherFile(observation.FileName))
        {
            if (observation.FollowsGap)
            {
                anotherStartedAt = StartFromElapsed(observation);
            }

            return true;
        }

        if (observation.FollowsGap && StartFromElapsed(observation) is { } start && start > StartedAt + SameStartTolerance)
        {
            anotherStartedAt = start;
            return true;
        }

        return false;
    }

    private bool IsOtherFile(string? fileName) =>
        FileName is { } current && !string.IsNullOrEmpty(fileName) && !string.Equals(current, fileName, StringComparison.Ordinal);

    private void Observe(PrinterObservation observation)
    {
        // Some printers report the file name only after they start printing.
        if (FileName is null && !string.IsNullOrEmpty(observation.FileName))
        {
            FileName = observation.FileName;
        }

        Measure(observation);
        PrintDuration = Bounded(observation.PrintDuration) ?? PrintDuration;

        if (observation.State == UniversalPrinterState.Paused)
        {
            PausedSince ??= observation.At;
        }
        else
        {
            EndPause(observation.At);
        }
    }

    // A value the printer stops reporting keeps the last one it did.
    private void Measure(PrinterObservation observation)
    {
        Progress = observation.Progress is { } progress && double.IsFinite(progress) ? Math.Clamp(progress, 0, 1) : Progress;
        CurrentLayer = observation.CurrentLayer is >= 0 and <= MaxLayers ? observation.CurrentLayer : CurrentLayer;
        LayersCount = observation.LayersCount is > 0 and <= MaxLayers ? observation.LayersCount : LayersCount;
        FilamentUsedMm = observation.FilamentUsedMm is { } filament && double.IsFinite(filament) && filament is >= 0 and <= MaxFilamentUsedMm
            ? filament
            : FilamentUsedMm;

        if (!string.IsNullOrWhiteSpace(observation.FailureMessage))
        {
            var message = observation.FailureMessage.Trim();
            FailureMessage = message.Length > MaxFailureMessageLength ? message[..MaxFailureMessageLength] : message;
        }
    }

    // A measured length is weighed with the file's own grams per millimetre, which holds for its filament's density and
    // diameter; without one, the planned weight times how far the job got is an estimate. A completed job got all the way.
    private void WeighFilament()
    {
        var progress = Outcome == PrintJobOutcome.Completed ? 1 : Progress;
        if (FilamentUsedMm is { } measured && PlannedFilamentMm is { } length && PlannedFilamentGrams is { } weight)
        {
            FilamentUsedGrams = Math.Min(measured * weight / length, MaxFilamentGrams);
            FilamentUsedEstimated = false;
        }
        else if (PlannedFilamentGrams is { } planned && progress is { } share)
        {
            FilamentUsedGrams = planned * share;
            FilamentUsedEstimated = true;
        }
        else
        {
            FilamentUsedGrams = null;
            FilamentUsedEstimated = null;
        }
    }

    private static double? Positive(double? value, double max) =>
        value is { } v && double.IsFinite(v) && v > 0 && v <= max ? v : null;

    private static bool IsColor(string? value) =>
        value is { Length: 6 } && !value.AsSpan().ContainsAnyExcept(HexDigits);

    private void EndPause(DateTimeOffset at)
    {
        if (PausedSince is { } since)
        {
            PausedFor += Clamp(at - since);
            PausedSince = null;
        }
    }

    private static DateTimeOffset? StartFromElapsed(PrinterObservation observation) =>
        Bounded(observation.TotalDuration) is { } total ? observation.At - total : null;

    private static TimeSpan? Bounded(TimeSpan? reported) =>
        reported is { } value && value >= TimeSpan.Zero && value <= MaxReportedDuration ? value : null;

    private static TimeSpan Clamp(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value;

    private static PrintJobOutcome? OutcomeOf(UniversalPrinterState state) => state switch
    {
        UniversalPrinterState.Completed => PrintJobOutcome.Completed,
        UniversalPrinterState.Failed or UniversalPrinterState.Error => PrintJobOutcome.Failed,
        UniversalPrinterState.Cancelled => PrintJobOutcome.Cancelled,
        UniversalPrinterState.Idle => PrintJobOutcome.Unknown,
        _ => null,
    };
}
