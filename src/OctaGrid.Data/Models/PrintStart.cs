using OctaGrid.Extensions.Models;

namespace OctaGrid.Data.Models;

/// <summary>
/// A print OctaGrid asked a printer to start, kept until the job it began takes it (<see cref="PrintJob.TakeStart"/>).
/// The printer may report the print before the command returns, so the start is recorded before it is sent and matched
/// to the next job started on that printer for that file within <see cref="Window"/>. An aggregate of its own, one per printer: the next
/// start replaces it, and a print started at the printer takes none.
/// </summary>
public sealed class PrintStart : Entity
{
    /// <summary>How long after the command the printer may report the print, which includes heating and levelling.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    // How much earlier than the command a job may seem to start: its start is the agent's or the printer's time, the
    // command's the backend's.
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(2);

    // For EF.
    private PrintStart()
    {
    }

    public Guid WorkspaceId { get; private set; }

    public Guid PrinterId { get; private set; }

    /// <summary>The started file's name on the printer.</summary>
    public string FileName { get; private set; } = string.Empty;

    /// <summary>The plate the user chose; null when the start named none.</summary>
    public int? Plate { get; private set; }

    /// <summary>The start options the user chose, by key; empty for the connector's defaults.</summary>
    public IReadOnlyDictionary<string, string> Options { get; private set; } = new Dictionary<string, string>();

    /// <summary>The library file the printer's file was sent from, when it was.</summary>
    public Guid? LibraryFileId { get; private set; }

    public string? LibraryFileSha256 { get; private set; }

    /// <summary>The size the printer's file had just after the library file was sent.</summary>
    public long? LibraryFileSize { get; private set; }

    public Guid UserId { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    /// <summary>Records a start the user asked for. Its choices are validated by the caller.</summary>
    /// <param name="copy">The library file sent to the printer under <paramref name="fileName"/>, when one was.</param>
    public static PrintStart Record(
        Guid workspaceId, Guid printerId, Guid userId, string fileName, PrintStartChoices? choices, LibraryFileCopy? copy, DateTimeOffset requestedAt)
    {
        var start = new PrintStart { Id = Guid.NewGuid(), WorkspaceId = workspaceId, PrinterId = printerId };
        start.Replace(userId, fileName, choices, copy, requestedAt);
        return start;
    }

    /// <summary>Replaces the start with a newer one on the same printer.</summary>
    public void Replace(Guid userId, string fileName, PrintStartChoices? choices, LibraryFileCopy? copy, DateTimeOffset requestedAt)
    {
        UserId = userId;
        FileName = fileName;
        Plate = choices?.Plate;
        Options = choices?.Options is { } options ? new Dictionary<string, string>(options) : new Dictionary<string, string>();
        LibraryFileId = copy?.LibraryFileId;
        LibraryFileSha256 = copy?.Sha256;
        LibraryFileSize = copy?.SizeBytes;
        RequestedAt = requestedAt;
    }

    /// <summary>Whether <paramref name="job"/>, just found on the start's printer, is the print this start began.</summary>
    public bool Began(PrintJob job) =>
        job.PrinterId == PrinterId
        && job.FileName is { } name && PrintFileNames.IsJobOf(FileName, name)
        && job.StartedAt >= RequestedAt - ClockTolerance
        && job.StartedAt <= RequestedAt + Window;
}
