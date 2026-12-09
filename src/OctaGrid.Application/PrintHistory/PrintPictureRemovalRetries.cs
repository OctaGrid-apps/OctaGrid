using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Events;

namespace OctaGrid.Application.PrintHistory;

/// <summary>A stored print picture's image.</summary>
public sealed record PrintPictureKey(Guid WorkspaceId, Guid PictureId);

/// <summary>
/// Images of removed print pictures whose deletion failed, tried again while the backend runs. A restart forgets what
/// is waiting: those images stay in the store.
/// </summary>
public sealed class PrintPictureRemovalRetries : BackgroundRetries<PrintPictureKey>
{
    private readonly ILogger<PrintPictureRemovalRetries> _logger;

    public PrintPictureRemovalRetries(IServiceScopeFactory scopes, TimeProvider? time = null, ILogger<PrintPictureRemovalRetries>? logger = null)
        : base(scopes, time)
    {
        _logger = logger ?? NullLogger<PrintPictureRemovalRetries>.Instance;
    }

    protected override Task RetryAsync(IServiceProvider services, PrintPictureKey key, CancellationToken cancellationToken) =>
        services.GetRequiredService<IPrintPictureStore>().DeleteAsync(key.WorkspaceId, key.PictureId, cancellationToken);

    protected override void StillFailing(Exception exception, PrintPictureKey key) =>
        _logger.LogWarning(exception, "Could not delete the image of print picture {PictureId} yet; trying again later", key.PictureId);
}
