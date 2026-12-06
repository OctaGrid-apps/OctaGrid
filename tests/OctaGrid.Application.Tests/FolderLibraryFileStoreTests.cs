using OctaGrid.Application.Library;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.Tests;

/// <summary>Which failure a store reports when receiving content goes wrong.</summary>
public class FolderLibraryFileStoreTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_source_that_cannot_be_read_is_not_blamed_on_the_library_storage()
    {
        using var folder = new TempLibraryFolder();
        await using var removed = new UnreadableStream();

        var error = await Assert.ThrowsAsync<ValidationException>(() => folder.Store.StageAsync(removed, 1024, Token));

        Assert.DoesNotContain("storage", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(folder.Files());
    }

    [Fact]
    public async Task A_storage_that_cannot_be_written_is_reported_as_unavailable()
    {
        var blocker = Path.GetTempFileName();
        try
        {
            // A file where the staging folder has to be.
            var store = new FolderLibraryFileStore(blocker);

            await Assert.ThrowsAsync<StorageUnavailableException>(() => store.StageAsync(new MemoryStream([1]), 1024, Token));
        }
        finally
        {
            File.Delete(blocker);
        }
    }

    private sealed class UnreadableStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new IOException("The device was removed.");

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("The device was removed.");

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
