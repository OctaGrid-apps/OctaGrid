using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// Keeps the images of <see cref="Data.Models.PrintPicture"/>s outside the database, under the picture's workspace and
/// id only. The host chooses the implementation. Failures to reach or write the storage are
/// <see cref="StorageUnavailableException"/>.
/// </summary>
public interface IPrintPictureStore
{
    /// <summary>Keeps <paramref name="image"/> as the picture's image, replacing what was there.</summary>
    Task SaveAsync(Guid workspaceId, Guid pictureId, ReadOnlyMemory<byte> image, CancellationToken cancellationToken);

    /// <exception cref="NotFoundException">Nothing is stored for the picture.</exception>
    Task<byte[]> ReadAsync(Guid workspaceId, Guid pictureId, CancellationToken cancellationToken);

    /// <summary>Removes the picture's image. Nothing there is not a failure.</summary>
    Task DeleteAsync(Guid workspaceId, Guid pictureId, CancellationToken cancellationToken);
}
