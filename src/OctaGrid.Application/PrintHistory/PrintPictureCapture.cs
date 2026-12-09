using OctaGrid.Application.Events;
using OctaGrid.Data.Events;

namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// Queues a print job's picture for capture once its start is saved, while the printer still runs it. Only queued:
/// the capture itself reads from the printer, which the outbox must not wait for (<see cref="PrintPictureCaptures"/>).
/// </summary>
public sealed class PrintPictureCapture : IDomainEventHandler
{
    private readonly PrintPictureCaptures _captures;

    public PrintPictureCapture(PrintPictureCaptures captures)
    {
        _captures = captures;
    }

    /// <inheritdoc />
    public Task HandleAsync(DomainEvent domainEvent, CancellationToken cancellationToken)
    {
        if (domainEvent is PrintJobStarted started)
        {
            _captures.Enqueue(started.PrintJobId);
        }

        return Task.CompletedTask;
    }
}
