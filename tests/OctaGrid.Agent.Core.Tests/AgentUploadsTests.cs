using System.Runtime.Versioning;
using OctaGrid.Agent.Core.Link;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Testing;

namespace OctaGrid.Agent.Core.Tests;

public sealed class AgentUploadsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "octagrid-tests", "uploads", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string[] FilesOnDisk() => Directory.Exists(_folder) ? Directory.GetFiles(_folder) : [];

    [Fact]
    public async Task Pieces_sent_in_order_come_back_as_one_file()
    {
        using var uploads = new AgentUploads(_folder);
        var id = uploads.Begin(length: 5);

        await uploads.AppendAsync(id, 0, new byte[] { 1, 2, 3 }, Ct);
        await uploads.AppendAsync(id, 1, new byte[] { 4, 5 }, Ct);
        using var received = await uploads.CompleteAsync(id, extension: null, Ct);

        Assert.Equal(5, received.Length);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, await File.ReadAllBytesAsync(received.Path, Ct));
    }

    [Fact]
    public async Task The_file_is_deleted_when_the_received_upload_is_disposed()
    {
        using var uploads = new AgentUploads(_folder);
        var id = uploads.Begin(null);
        await uploads.AppendAsync(id, 0, new byte[] { 1 }, Ct);

        var received = await uploads.CompleteAsync(id, ".octaext", Ct);
        Assert.EndsWith(".octaext", received.Path);
        Assert.True(File.Exists(received.Path));
        received.Dispose();

        Assert.Empty(FilesOnDisk());
    }

    [Fact]
    public async Task A_piece_out_of_order_is_refused()
    {
        using var uploads = new AgentUploads(_folder);
        var id = uploads.Begin(null);
        await uploads.AppendAsync(id, 0, new byte[] { 1 }, Ct);

        await Assert.ThrowsAsync<ValidationException>(() => uploads.AppendAsync(id, 2, new byte[] { 2 }, Ct));
    }

    [Fact]
    public void An_upload_announced_as_too_large_is_refused_before_anything_is_sent()
    {
        using var uploads = new AgentUploads(_folder, maxBytes: 10);

        Assert.Throws<ValidationException>(() => uploads.Begin(11));
        Assert.Empty(FilesOnDisk());
    }

    [Fact]
    public async Task An_upload_that_grows_over_the_limit_is_refused()
    {
        using var uploads = new AgentUploads(_folder, maxBytes: 3);
        var id = uploads.Begin(null);
        await uploads.AppendAsync(id, 0, new byte[] { 1, 2 }, Ct);

        await Assert.ThrowsAsync<ValidationException>(() => uploads.AppendAsync(id, 1, new byte[] { 3, 4 }, Ct));
    }

    [Fact]
    public async Task A_piece_larger_than_the_chunk_size_is_refused()
    {
        using var uploads = new AgentUploads(_folder);
        var id = uploads.Begin(null);

        await Assert.ThrowsAsync<ValidationException>(
            () => uploads.AppendAsync(id, 0, new byte[AgentUploads.MaxChunkSize + 1], Ct));
    }

    [Fact]
    public async Task An_aborted_upload_leaves_no_file_and_cannot_be_used()
    {
        using var uploads = new AgentUploads(_folder);
        var id = uploads.Begin(null);
        await uploads.AppendAsync(id, 0, new byte[] { 1 }, Ct);

        await uploads.AbortAsync(id);
        await uploads.AbortAsync(id);

        Assert.Empty(FilesOnDisk());
        await Assert.ThrowsAsync<ValidationException>(() => uploads.CompleteAsync(id, null, Ct));
    }

    [Fact]
    public async Task An_upload_cannot_be_used_twice()
    {
        using var uploads = new AgentUploads(_folder);
        var id = uploads.Begin(null);
        using var first = await uploads.CompleteAsync(id, null, Ct);

        await Assert.ThrowsAsync<ValidationException>(() => uploads.CompleteAsync(id, null, Ct));
    }

    [Fact]
    public async Task An_upload_that_received_nothing_for_a_while_is_discarded_when_the_next_one_starts()
    {
        var time = new ManualTime();
        using var uploads = new AgentUploads(_folder, idleTimeout: TimeSpan.FromMinutes(10), timeProvider: time);
        var abandoned = uploads.Begin(null);
        await uploads.AppendAsync(abandoned, 0, new byte[] { 1 }, Ct);

        time.Now += TimeSpan.FromMinutes(11);
        var fresh = uploads.Begin(null);

        await Assert.ThrowsAsync<ValidationException>(() => uploads.AppendAsync(abandoned, 1, new byte[] { 2 }, Ct));
        Assert.Single(FilesOnDisk());
        await uploads.AbortAsync(fresh);
    }

    [Fact]
    public async Task An_upload_that_received_nothing_for_a_while_is_discarded_without_another_one()
    {
        var time = new ManualTimeProvider();
        using var uploads = new AgentUploads(_folder, idleTimeout: TimeSpan.FromMinutes(10), timeProvider: time);
        var id = uploads.Begin(null);
        time.Advance(TimeSpan.FromMinutes(9));
        await uploads.AppendAsync(id, 0, new byte[] { 1 }, Ct);

        time.Advance(TimeSpan.FromMinutes(9));
        Assert.Single(FilesOnDisk());
        time.Advance(TimeSpan.FromMinutes(3));

        Assert.Empty(FilesOnDisk());
        await Assert.ThrowsAsync<ValidationException>(() => uploads.CompleteAsync(id, null, Ct));
    }

    [Fact]
    public async Task Uploads_over_the_limit_are_refused_until_another_ends()
    {
        using var uploads = new AgentUploads(_folder);
        var held = new List<Guid>();
        for (var i = 0; i < 8; i++)
        {
            held.Add(uploads.Begin(null));
        }

        Assert.Throws<ValidationException>(() => uploads.Begin(null));
        Assert.Equal(8, FilesOnDisk().Length);

        // A finished upload still takes up room, until what uses it is done with the file.
        var received = await uploads.CompleteAsync(held[0], null, Ct);
        Assert.Throws<ValidationException>(() => uploads.Begin(null));
        received.Dispose();
        received.Dispose();
        await uploads.AbortAsync(uploads.Begin(null));
        await uploads.AbortAsync(held[1]);
        uploads.Begin(null);
        uploads.Begin(null);
        Assert.Throws<ValidationException>(() => uploads.Begin(null));
    }

    [Fact]
    public async Task Uploads_that_would_together_take_too_much_room_are_refused_before_anything_is_sent()
    {
        using var uploads = new AgentUploads(_folder);
        var held = Enumerable.Range(0, 4).Select(_ => uploads.Begin(AgentUploads.DefaultMaxBytes)).ToList();

        Assert.Throws<ValidationException>(() => uploads.Begin(1));
        Assert.Equal(4, FilesOnDisk().Length);

        await uploads.AbortAsync(held[0]);
        uploads.Begin(1);
    }

    [Fact]
    public async Task Disposing_discards_what_is_unfinished()
    {
        var uploads = new AgentUploads(_folder);
        var id = uploads.Begin(null);
        await uploads.AppendAsync(id, 0, new byte[] { 1 }, Ct);

        uploads.Dispose();

        Assert.Empty(FilesOnDisk());
    }

    [Fact]
    public async Task A_completion_cancelled_before_the_handoff_leaves_no_file()
    {
        using var uploads = new AgentUploads(_folder);
        var id = uploads.Begin(null);
        await uploads.AppendAsync(id, 0, new byte[] { 1 }, Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => uploads.CompleteAsync(id, null, new CancellationToken(canceled: true)));

        Assert.Empty(FilesOnDisk());
    }

    [Fact]
    public async Task A_completion_that_cannot_rename_the_file_leaves_no_upload_behind()
    {
        using var uploads = new AgentUploads(_folder);
        var id = uploads.Begin(null);
        await uploads.AppendAsync(id, 0, new byte[] { 1 }, Ct);
        var taken = Path.Combine(_folder, $"{id:N}.octaext");
        await File.WriteAllBytesAsync(taken, [9], Ct);

        await Assert.ThrowsAsync<IOException>(() => uploads.CompleteAsync(id, ".octaext", Ct));

        Assert.Equal(new[] { taken }, FilesOnDisk());
    }

    [Fact]
    public async Task Content_swapped_after_the_upload_was_completed_is_not_used()
    {
        using var uploads = new AgentUploads(_folder);
        var id = uploads.Begin(null);
        await uploads.AppendAsync(id, 0, new byte[] { 1, 2, 3 }, Ct);
        using var received = await uploads.CompleteAsync(id, ".octaext", Ct);
        var other = Path.Combine(_folder, "other");
        await File.WriteAllBytesAsync(other, [9, 9, 9], Ct);

        try
        {
            File.Move(other, received.Path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows does not let go of a file that is in use, which protects the content as well.
        }

        var content = new byte[3];
        await received.Content.ReadExactlyAsync(content, Ct);
        Assert.Equal(new byte[] { 1, 2, 3 }, content);
    }

    [Fact]
    public void An_upload_folder_that_is_a_link_is_refused()
    {
        var elsewhere = _folder + "-elsewhere";
        Directory.CreateDirectory(elsewhere);
        FolderLink.Create(_folder, elsewhere);
        using var uploads = new AgentUploads(_folder);

        var error = Assert.Throws<ValidationException>(() => uploads.Begin(null));

        Assert.Contains(_folder, error.Message);

        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
        Directory.Delete(_folder);
        Directory.Delete(elsewhere);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task An_upload_can_be_read_only_by_the_current_user()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes do not exist on Windows.");
        using var uploads = new AgentUploads(_folder);
        var id = uploads.Begin(null);

        Assert.Equal(PrivateFolderTests.OwnerOnlyFolder, File.GetUnixFileMode(_folder));
        Assert.Equal(PrivateFolderTests.OwnerOnlyFile, File.GetUnixFileMode(Assert.Single(FilesOnDisk())));
        using var received = await uploads.CompleteAsync(id, ".octaext", Ct);
        Assert.Equal(PrivateFolderTests.OwnerOnlyFile, File.GetUnixFileMode(received.Path));
    }

    [Fact]
    public async Task Files_a_crashed_agent_left_behind_are_deleted_but_never_recent_or_unknown_ones()
    {
        Directory.CreateDirectory(_folder);
        var time = new ManualTime();
        string Leave(string name, TimeSpan age)
        {
            var path = Path.Combine(_folder, name);
            File.WriteAllBytes(path, [1]);
            File.SetLastWriteTimeUtc(path, (time.Now - age).UtcDateTime);
            return path;
        }

        Leave($"{Guid.NewGuid():N}.upload", TimeSpan.FromHours(25));
        Leave($"{Guid.NewGuid():N}.octaext", TimeSpan.FromHours(25));
        var recent = Leave($"{Guid.NewGuid():N}.upload", TimeSpan.FromHours(23));
        var unknown = Leave("notes.txt", TimeSpan.FromHours(25));
        using var uploads = new AgentUploads(_folder, timeProvider: time);

        await uploads.AbortAsync(uploads.Begin(null));

        Assert.Equal(new[] { recent, unknown }.Order(), FilesOnDisk().Order());
    }

    [Fact]
    public async Task An_old_upload_that_is_still_in_use_survives_the_cleanup()
    {
        var time = new ManualTime { Now = TimeProvider.System.GetUtcNow() };
        using var uploads = new AgentUploads(_folder, idleTimeout: TimeSpan.FromDays(10), timeProvider: time);
        var unfinished = uploads.Begin(null);
        await uploads.AppendAsync(unfinished, 0, new byte[] { 1 }, Ct);
        var finished = uploads.Begin(null);
        using var received = await uploads.CompleteAsync(finished, ".octaext", Ct);

        time.Now += TimeSpan.FromDays(2);
        uploads.Begin(null);

        Assert.True(File.Exists(received.Path));
        using var completed = await uploads.CompleteAsync(unfinished, null, Ct);
        Assert.Equal(1, completed.Length);
    }

    [Fact]
    public async Task An_old_upload_survives_the_cleanup_of_another_that_starts_while_it_completes()
    {
        var time = new ManualTime { Now = TimeProvider.System.GetUtcNow() };
        AgentUploads? uploads = null;
        Task<Guid>? other = null;
        uploads = new AgentUploads(_folder, idleTimeout: TimeSpan.FromDays(10), timeProvider: time)
        {
            OpenFile = path => other is not null
                ? new FileStream(path, FileMode.CreateNew)
                : new ClosingStream(path, () =>
                {
                    // Without protection the other upload starts, and cleans up, within this wait.
                    other = Task.Run(() => uploads!.Begin(null));
                    other.Wait(TimeSpan.FromMilliseconds(500));
                }),
        };
        using (uploads)
        {
            var id = uploads.Begin(null);
            await uploads.AppendAsync(id, 0, new byte[] { 1 }, Ct);
            time.Now += TimeSpan.FromDays(2);

            using var received = await uploads.CompleteAsync(id, ".octaext", Ct);

            Assert.Equal(1, received.Length);
            Assert.True(File.Exists(received.Path));
            await other!;
        }
    }

    [Fact]
    public async Task An_abort_during_a_write_waits_for_the_write_then_discards_the_upload()
    {
        HeldStream? stream = null;
        using var uploads = new AgentUploads(_folder) { OpenFile = path => stream = new HeldStream(path) };
        var id = uploads.Begin(null);

        var append = uploads.AppendAsync(id, 0, new byte[] { 1 }, Ct);
        await stream!.Writing;
        var abort = uploads.AbortAsync(id);
        Assert.False(abort.IsCompleted);

        stream.Release();
        await append;
        await abort;

        Assert.False(stream.DisposedDuringWrite);
        Assert.Empty(FilesOnDisk());
        await Assert.ThrowsAsync<ValidationException>(() => uploads.AppendAsync(id, 1, new byte[] { 2 }, Ct));
    }

    [Fact]
    public async Task An_upload_whose_file_cannot_be_written_leaves_nothing_behind()
    {
        using var uploads = new AgentUploads(_folder) { OpenFile = path => new FullDiskStream(path, failingWrite: 0) };
        var id = uploads.Begin(1);
        await Assert.ThrowsAsync<IOException>(() => uploads.AppendAsync(id, 0, new byte[] { 1 }, Ct));

        await uploads.AbortAsync(id);

        Assert.Empty(FilesOnDisk());
    }

    [Fact]
    public async Task An_upload_with_a_failed_write_takes_no_more_pieces_and_is_never_used()
    {
        using var uploads = new AgentUploads(_folder) { OpenFile = path => new FullDiskStream(path, failingWrite: 1) };
        var id = uploads.Begin(null, chunksInFlight: 8);
        await uploads.AppendAsync(id, 0, new byte[] { 1 }, Ct);
        await Assert.ThrowsAsync<IOException>(() => uploads.AppendAsync(id, 1, new byte[] { 2 }, Ct));

        await Assert.ThrowsAsync<ValidationException>(() => uploads.AppendAsync(id, 2, new byte[] { 3 }, Ct));
        await Assert.ThrowsAsync<ValidationException>(() => uploads.CompleteAsync(id, null, Ct));

        Assert.Empty(FilesOnDisk());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task An_upload_of_another_size_than_announced_is_not_used(int received)
    {
        using var uploads = new AgentUploads(_folder);
        var id = uploads.Begin(2);
        await uploads.AppendAsync(id, 0, new byte[received], Ct);

        await Assert.ThrowsAsync<ValidationException>(() => uploads.CompleteAsync(id, null, Ct));

        Assert.Empty(FilesOnDisk());
    }

    /// <summary>A file stream with one write that fails halfway, and that fails again when it is closed.</summary>
    private sealed class FullDiskStream : FileStream
    {
        private readonly int _failingWrite;
        private int _writes;

        public FullDiskStream(string path, int failingWrite)
            : base(path, FileMode.CreateNew)
        {
            _failingWrite = failingWrite;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await base.WriteAsync(buffer, cancellationToken);
            if (_writes++ == _failingWrite)
            {
                throw new IOException("The disk is full.");
            }
        }

        protected override void Dispose(bool disposing)
        {
            var open = CanWrite;
            base.Dispose(disposing);
            if (disposing && open)
            {
                throw new IOException("The disk is full.");
            }
        }
    }

    /// <summary>A file stream that calls back once, right after its file was closed.</summary>
    private sealed class ClosingStream : FileStream
    {
        private Action? _closed;

        public ClosingStream(string path, Action closed)
            : base(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true)
        {
            _closed = closed;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            Interlocked.Exchange(ref _closed, null)?.Invoke();
        }
    }

    /// <summary>A file stream whose writes wait until the test lets them finish.</summary>
    private sealed class HeldStream : FileStream
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _writing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _inWrite;

        public HeldStream(string path)
            : base(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true)
        {
        }

        public bool DisposedDuringWrite { get; private set; }

        public Task Writing => _writing.Task;

        public void Release() => _release.TrySetResult();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _inWrite = true;
            _writing.TrySetResult();
            await _release.Task;
            await base.WriteAsync(buffer, cancellationToken);
            _inWrite = false;
        }

        protected override void Dispose(bool disposing)
        {
            DisposedDuringWrite |= _inWrite;
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            DisposedDuringWrite |= _inWrite;
            return base.DisposeAsync();
        }
    }
}
