using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.Tests;

/// <summary>A picture is stored whole or not at all: a save that does not finish leaves nothing behind.</summary>
public sealed class FolderPrintPictureStoreTests : IDisposable
{
    private static readonly Guid Workspace = Guid.NewGuid();
    private static readonly byte[] Image = [1, 2, 3];

    private readonly TempPictureFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_saved_picture_reads_back_and_leaves_no_partial_file()
    {
        var pictureId = Guid.NewGuid();

        await _folder.Store.SaveAsync(Workspace, pictureId, Image, Token);

        Assert.Equal(Image, await _folder.Store.ReadAsync(Workspace, pictureId, Token));
        Assert.Single(_folder.Files());
    }

    [Fact]
    public async Task A_cancelled_save_leaves_nothing()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _folder.Store.SaveAsync(Workspace, Guid.NewGuid(), Image, cancelled.Token));

        Assert.Empty(_folder.Files());
    }

    [Fact]
    public async Task A_save_that_cannot_put_the_picture_in_place_leaves_no_partial_file()
    {
        var pictureId = Guid.NewGuid();
        // A folder where the picture belongs: writing aside works, moving it into place does not.
        var path = Path.Combine(_folder.Root, Workspace.ToString("N"), pictureId.ToString("N"));
        Directory.CreateDirectory(path);

        await Assert.ThrowsAsync<StorageUnavailableException>(() => _folder.Store.SaveAsync(Workspace, pictureId, Image, Token));

        Assert.Empty(_folder.Files());
    }
}
