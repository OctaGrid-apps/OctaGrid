using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Events;

namespace OctaGrid.Application.Library;

/// <summary>
/// Library content whose deletion failed, tried again while the backend runs, so that storage which is unavailable
/// does not hold up the outbox's other events. A restart forgets what is waiting: that content stays in the storage.
/// </summary>
public sealed class LibraryContentRetries : BackgroundRetries<LibraryFileKey>
{
    private readonly ILogger<LibraryContentRetries> _logger;

    public LibraryContentRetries(IServiceScopeFactory scopes, TimeProvider? time = null, ILogger<LibraryContentRetries>? logger = null)
        : base(scopes, time)
    {
        _logger = logger ?? NullLogger<LibraryContentRetries>.Instance;
    }

    protected override Task RetryAsync(IServiceProvider services, LibraryFileKey key, CancellationToken cancellationToken) =>
        services.GetRequiredService<ILibraryFileStore>().DeleteAsync(key, cancellationToken);

    protected override void StillFailing(Exception exception, LibraryFileKey key) =>
        _logger.LogWarning(exception, "Could not delete the {Item} of library file {FileId} yet; trying again later", key.Item, key.FileId);
}
