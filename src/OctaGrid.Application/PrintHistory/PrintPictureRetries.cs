using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Events;

namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// Print jobs whose picture could not be captured, tried again while the backend runs and the job does. A try after
/// the job ended is the last: the picture of the started plate is only to be had while it runs, and an agent that
/// stays away would otherwise be asked for ever. A restart forgets what is waiting; those jobs keep no picture.
/// </summary>
public sealed class PrintPictureRetries : BackgroundRetries<Guid>
{
    private readonly ILogger<PrintPictureRetries> _logger;

    public PrintPictureRetries(IServiceScopeFactory scopes, TimeProvider? time = null, ILogger<PrintPictureRetries>? logger = null)
        : base(scopes, time)
    {
        _logger = logger ?? NullLogger<PrintPictureRetries>.Instance;
    }

    protected override async Task RetryAsync(IServiceProvider services, Guid printJobId, CancellationToken cancellationToken)
    {
        var pictures = services.GetRequiredService<PrintPictures>();
        try
        {
            await pictures.CaptureAsync(printJobId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (await pictures.IsRunningAsync(printJobId, cancellationToken))
            {
                throw;
            }

            _logger.LogWarning(ex, "Gave up capturing the picture of print job {PrintJobId}, which has ended", printJobId);
        }
    }

    protected override void StillFailing(Exception exception, Guid printJobId) =>
        _logger.LogWarning(exception, "Could not capture the picture of print job {PrintJobId} yet; trying again later", printJobId);
}
