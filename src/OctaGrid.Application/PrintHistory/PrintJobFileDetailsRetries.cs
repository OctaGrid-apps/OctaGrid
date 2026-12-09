using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Events;

namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// Print jobs whose file details could not be read, tried again while the backend runs, also after the job ended: the
/// details describe the file, which stays on the printer. A restart forgets what is waiting; those jobs keep none.
/// </summary>
public sealed class PrintJobFileDetailsRetries : BackgroundRetries<Guid>
{
    private readonly ILogger<PrintJobFileDetailsRetries> _logger;

    public PrintJobFileDetailsRetries(IServiceScopeFactory scopes, TimeProvider? time = null, ILogger<PrintJobFileDetailsRetries>? logger = null)
        : base(scopes, time)
    {
        _logger = logger ?? NullLogger<PrintJobFileDetailsRetries>.Instance;
    }

    protected override Task RetryAsync(IServiceProvider services, Guid printJobId, CancellationToken cancellationToken) =>
        services.GetRequiredService<PrintJobFileDetails>().RecordAsync(printJobId, cancellationToken);

    protected override void StillFailing(Exception exception, Guid printJobId) =>
        _logger.LogWarning(exception, "Could not read the file details of print job {PrintJobId} yet; trying again later", printJobId);
}
