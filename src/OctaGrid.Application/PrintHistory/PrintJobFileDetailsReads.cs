using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Events;

namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// Print jobs whose file details are to be read. Apart from the outbox, because a read can mean downloading a Bambu
/// 3MF over FTPS. A read that fails goes to <see cref="PrintJobFileDetailsRetries"/>.
/// </summary>
public sealed class PrintJobFileDetailsReads : BackgroundQueue<Guid>
{
    private readonly ILogger<PrintJobFileDetailsReads> _logger;

    public PrintJobFileDetailsReads(
        IServiceScopeFactory scopes, PrintJobFileDetailsRetries retries, ILogger<PrintJobFileDetailsReads>? logger = null)
        : base(scopes, retries)
    {
        _logger = logger ?? NullLogger<PrintJobFileDetailsReads>.Instance;
    }

    protected override Task ProcessAsync(IServiceProvider services, Guid printJobId, CancellationToken cancellationToken) =>
        services.GetRequiredService<PrintJobFileDetails>().RecordAsync(printJobId, cancellationToken);

    protected override void Failed(Exception exception, Guid printJobId) =>
        _logger.LogWarning(exception, "Could not read the file details of print job {PrintJobId}; they are tried again later", printJobId);
}
