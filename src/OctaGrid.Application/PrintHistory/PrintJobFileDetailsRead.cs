using OctaGrid.Application.Events;
using OctaGrid.Data.Events;

namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// Queues the reading of a started job's file details in <see cref="PrintJobFileDetailsReads"/>, and returns at once:
/// a handler that waited on the agent would hold up every event saved after it.
/// </summary>
public sealed class PrintJobFileDetailsRead : IDomainEventHandler
{
    private readonly PrintJobFileDetailsReads _reads;

    public PrintJobFileDetailsRead(PrintJobFileDetailsReads reads)
    {
        _reads = reads;
    }

    public Task HandleAsync(DomainEvent domainEvent, CancellationToken cancellationToken)
    {
        if (domainEvent is PrintJobStarted started)
        {
            _reads.Enqueue(started.PrintJobId);
        }

        return Task.CompletedTask;
    }
}
