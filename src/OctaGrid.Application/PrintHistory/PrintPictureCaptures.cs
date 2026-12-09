using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Events;

namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// Print jobs whose picture is to be captured. Apart from the outbox, because a capture reads from the printer (a Bambu
/// 3MF over FTPS). A capture that fails, or takes longer than <see cref="PrintPictures.AgentTimeout"/>, goes to
/// <see cref="PrintPictureRetries"/>.
/// </summary>
public sealed class PrintPictureCaptures : BackgroundQueue<Guid>
{
    private readonly ILogger<PrintPictureCaptures> _logger;

    public PrintPictureCaptures(IServiceScopeFactory scopes, PrintPictureRetries retries, ILogger<PrintPictureCaptures>? logger = null)
        : base(scopes, retries)
    {
        _logger = logger ?? NullLogger<PrintPictureCaptures>.Instance;
    }

    protected override Task ProcessAsync(IServiceProvider services, Guid printJobId, CancellationToken cancellationToken) =>
        services.GetRequiredService<PrintPictures>().CaptureAsync(printJobId, cancellationToken);

    protected override void Failed(Exception exception, Guid printJobId) =>
        _logger.LogWarning(exception, "Could not capture the picture of print job {PrintJobId}; it is tried again later", printJobId);
}
