using OctaGrid.Data.Models;

namespace OctaGrid.Data.Events;

/// <summary>A printer started a print job.</summary>
/// <param name="PrintJobId">The job.</param>
/// <param name="WorkspaceId">The workspace of the printer.</param>
/// <param name="PrinterId">The printer that prints it.</param>
/// <param name="FileName">The file being printed, if the printer reported it.</param>
public sealed record PrintJobStarted(Guid PrintJobId, Guid WorkspaceId, Guid PrinterId, string? FileName) : DomainEvent;

/// <summary>A print job shows another picture, or none.</summary>
/// <param name="PrintJobId">The job.</param>
/// <param name="WorkspaceId">The workspace of the job.</param>
/// <param name="PictureId">The picture it shows now; null when it shows none.</param>
/// <param name="PrinterId">The printer of the job; null when it was deleted, or the event was saved before it named the printer.</param>
public sealed record PrintJobPictureChanged(Guid PrintJobId, Guid WorkspaceId, Guid? PictureId, Guid? PrinterId) : DomainEvent;

/// <summary>What a print job's file says was recorded on it.</summary>
/// <param name="PrintJobId">The job.</param>
/// <param name="WorkspaceId">The workspace of the job.</param>
/// <param name="PrinterId">The printer of the job; null when it was deleted, or the event was saved before it named the printer.</param>
public sealed record PrintJobDetailsRecorded(Guid PrintJobId, Guid WorkspaceId, Guid? PrinterId) : DomainEvent;

/// <summary>A print job was removed from the history.</summary>
/// <param name="PrintJobId">The job.</param>
/// <param name="WorkspaceId">The workspace of the job.</param>
/// <param name="PrinterId">The printer of the job; null when it was deleted, or the event was saved before it named the printer.</param>
public sealed record PrintJobDeleted(Guid PrintJobId, Guid WorkspaceId, Guid? PrinterId) : DomainEvent;

/// <summary>A print job ended.</summary>
/// <param name="PrintJobId">The job.</param>
/// <param name="WorkspaceId">The workspace of the printer.</param>
/// <param name="PrinterId">The printer that printed it; null only if the printer was already deleted when the job ended.</param>
/// <param name="FileName">The file that was printed, if the printer reported it.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="StartedAt">When it started; <see cref="DomainEvent.OccurredAt"/> is when it ended.</param>
public sealed record PrintJobFinished(
    Guid PrintJobId,
    Guid WorkspaceId,
    Guid? PrinterId,
    string? FileName,
    PrintJobOutcome Outcome,
    DateTimeOffset StartedAt) : DomainEvent
{
    /// <summary>How long it printed, without its pauses (see <see cref="PrintJob.PrintDuration"/>).</summary>
    public TimeSpan? PrintDuration { get; init; }

    /// <summary>The filament it used, in millimetres of filament, if the printer reported it.</summary>
    public double? FilamentUsedMm { get; init; }
}
