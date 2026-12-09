using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// Keeps what OctaGrid started on each printer (<see cref="PrintStart"/>) and which library files it sent there
/// (<see cref="LibraryFileCopy"/>), for the job the start begins. Best effort: they only add to the history, so a
/// failure is logged and never fails the command the user asked for.
/// </summary>
public sealed class PrintStartRecords
{
    private const int SaveAttempts = 3;

    private readonly OctaGridContext _context;
    private readonly ILogger<PrintStartRecords> _logger;
    private readonly TimeProvider _time;

    public PrintStartRecords(OctaGridContext context, TimeProvider? time = null, ILogger<PrintStartRecords>? logger = null)
    {
        _context = context;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<PrintStartRecords>.Instance;
    }

    /// <summary>
    /// Records a start before it is sent, because the printer may report the print before the command returns.
    /// </summary>
    /// <returns>The start, to <see cref="ForgetStartAsync"/> if it could not be sent; null when it was not recorded.</returns>
    public async Task<PrintStart?> RecordStartAsync(
        Guid userId, Guid printerId, string fileName, PrintStartChoices? choices, CancellationToken cancellationToken)
    {
        try
        {
            return await SaveAsync(
                async () =>
                {
                    var workspaceId = await _context.Printers
                        .Where(p => p.Id == printerId)
                        .Select(p => p.WorkspaceId)
                        .FirstAsync(cancellationToken);
                    var copy = await _context.LibraryFileCopies
                        .AsNoTracking()
                        .FirstOrDefaultAsync(c => c.PrinterId == printerId && c.FileName == fileName, cancellationToken);
                    var now = _time.GetUtcNow();
                    var start = await _context.PrintStarts.FirstOrDefaultAsync(s => s.PrinterId == printerId, cancellationToken);
                    if (start is null)
                    {
                        start = PrintStart.Record(workspaceId, printerId, userId, fileName, choices, copy, now);
                        _context.PrintStarts.Add(start);
                    }
                    else
                    {
                        start.Replace(userId, fileName, choices, copy, now);
                    }

                    return start;
                },
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not record the start of a print on printer {PrinterId}; its job will not show it", printerId);
            return null;
        }
    }

    /// <summary>Forgets a start that could not be sent, unless a newer one replaced it.</summary>
    public async Task ForgetStartAsync(PrintStart start)
    {
        try
        {
            await _context.PrintStarts
                .Where(s => s.Id == start.Id && s.RequestedAt == start.RequestedAt)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not forget a start on printer {PrinterId} that was not sent", start.PrinterId);
        }
    }

    /// <summary>
    /// Records that a library file was sent to a printer under <paramref name="fileName"/>. Not cancellable: the file is
    /// on the printer by then.
    /// </summary>
    /// <param name="storedSize">The file's size as the printer lists it after the send, when it could be read.</param>
    public async Task RecordCopyAsync(Guid libraryFileId, Guid printerId, string fileName, long? storedSize)
    {
        try
        {
            await SaveAsync(
                async () =>
                {
                    var file = await _context.LibraryFiles.AsNoTracking().FirstAsync(f => f.Id == libraryFileId);
                    var now = _time.GetUtcNow();
                    var copy = await _context.LibraryFileCopies
                        .FirstOrDefaultAsync(c => c.PrinterId == printerId && c.FileName == fileName);
                    if (copy is null)
                    {
                        copy = LibraryFileCopy.Record(file, printerId, fileName, storedSize, now);
                        _context.LibraryFileCopies.Add(copy);
                    }
                    else
                    {
                        copy.Replace(file, storedSize, now);
                    }

                    return copy;
                },
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not record library file {FileId} sent to printer {PrinterId}", libraryFileId, printerId);
        }
    }

    /// <summary>
    /// Forgets the library copy of a file a printer no longer has, or has replaced. Not cancellable: the printer's file
    /// has changed by then.
    /// </summary>
    public async Task ForgetCopyAsync(Guid printerId, string fileName)
    {
        try
        {
            await _context.LibraryFileCopies
                .Where(c => c.PrinterId == printerId && c.FileName == fileName)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not forget the library copy of a file changed on printer {PrinterId}", printerId);
        }
    }

    // Another start or send to the same printer may save first: it changed or removed the row (ConflictException), or
    // added the one this adds (the unique index). Either way, reading again and replacing it is right.
    private async Task<T> SaveAsync<T>(Func<Task<T>> change, CancellationToken cancellationToken)
        where T : Entity
    {
        for (var attempt = 1; ; attempt++)
        {
            var entity = await change();
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
                return entity;
            }
            catch (Exception ex)
            {
                // The context is shared with the rest of the request: an entity left tracked would be saved again later.
                _context.Entry(entity).State = EntityState.Detached;
                if (ex is not (ConflictException or DbUpdateException) || attempt >= SaveAttempts)
                {
                    throw;
                }
            }
        }
    }
}
