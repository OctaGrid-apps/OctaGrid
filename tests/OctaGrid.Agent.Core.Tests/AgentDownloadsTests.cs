using System.Runtime.Versioning;
using OctaGrid.Agent.Core.Link;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Testing;

namespace OctaGrid.Agent.Core.Tests;

public sealed class AgentDownloadsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "octagrid-tests", "downloads", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string[] FilesOnDisk() => Directory.Exists(_folder) ? Directory.GetFiles(_folder) : [];

    private static Func<Stream, CancellationToken, Task> Writing(byte[] content) =>
        (destination, ct) => destination.WriteAsync(content, ct).AsTask();

    private static async Task<byte[]> ReadToEndAsync(AgentDownloads downloads, Guid id)
    {
        var content = new List<byte>();
        for (var sequence = 0; ; sequence++)
        {
            var piece = await downloads.ReadAsync(id, sequence, Ct);
            if (piece.Length == 0)
            {
                return [.. content];
            }

            Assert.True(piece.Length <= AgentDownloads.MaxChunkSize);
            content.AddRange(piece);
        }
    }

    [Fact]
    public async Task A_download_folder_that_is_a_link_is_refused_before_anything_is_written()
    {
        var elsewhere = _folder + "-elsewhere";
        Directory.CreateDirectory(elsewhere);
        FolderLink.Create(_folder, elsewhere);
        using var downloads = new AgentDownloads(_folder);
        var filled = false;

        var error = await Assert.ThrowsAsync<ValidationException>(() => downloads.BeginAsync(
            (_, _) =>
            {
                filled = true;
                return Task.CompletedTask;
            },
            Ct));

        Assert.Contains(_folder, error.Message);
        Assert.False(filled);
        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
        Directory.Delete(_folder);
        Directory.Delete(elsewhere);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task A_download_can_be_read_only_by_the_current_user()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes do not exist on Windows.");
        using var downloads = new AgentDownloads(_folder);

        await downloads.BeginAsync(Writing([1]), Ct);

        Assert.Equal(PrivateFolderTests.OwnerOnlyFolder, File.GetUnixFileMode(_folder));
        Assert.Equal(PrivateFolderTests.OwnerOnlyFile, File.GetUnixFileMode(Assert.Single(FilesOnDisk())));
    }

    [Fact]
    public async Task A_file_a_crashed_agent_left_behind_is_deleted_when_the_next_download_starts()
    {
        Directory.CreateDirectory(_folder);
        var time = new ManualTime();
        var left = Path.Combine(_folder, $"{Guid.NewGuid():N}.download");
        await File.WriteAllBytesAsync(left, [1], Ct);
        File.SetLastWriteTimeUtc(left, time.Now.AddHours(-25).UtcDateTime);
        using var downloads = new AgentDownloads(_folder, timeProvider: time);

        await downloads.BeginAsync(Writing([1]), Ct);

        Assert.False(File.Exists(left));
    }

    [Fact]
    public async Task The_content_comes_back_in_pieces_and_the_file_is_gone_after_the_last()
    {
        using var downloads = new AgentDownloads(_folder);
        var content = Enumerable.Range(0, 150_000).Select(i => (byte)i).ToArray();

        var (id, length) = await downloads.BeginAsync(Writing(content), Ct);

        Assert.Equal(content.Length, length);
        Assert.Equal(content, await ReadToEndAsync(downloads, id));
        Assert.Equal(0, downloads.Count);
        Assert.Empty(FilesOnDisk());
    }

    [Fact]
    public async Task Content_over_the_limit_is_refused_and_nothing_is_kept()
    {
        using var downloads = new AgentDownloads(_folder, maxBytes: 10);

        await Assert.ThrowsAsync<ValidationException>(() => downloads.BeginAsync(Writing(new byte[11]), Ct));

        Assert.Equal(0, downloads.Count);
        Assert.Empty(FilesOnDisk());
    }

    [Fact]
    public async Task A_failed_fill_keeps_nothing()
    {
        using var downloads = new AgentDownloads(_folder);

        await Assert.ThrowsAsync<NotFoundException>(() => downloads.BeginAsync(
            async (destination, ct) =>
            {
                await destination.WriteAsync(new byte[] { 1, 2, 3 }, ct);
                throw new NotFoundException("'a.gcode' is not on the printer.");
            },
            Ct));

        Assert.Equal(0, downloads.Count);
        Assert.Empty(FilesOnDisk());
    }

    [Fact]
    public async Task A_piece_asked_for_out_of_order_is_refused()
    {
        using var downloads = new AgentDownloads(_folder);
        var (id, _) = await downloads.BeginAsync(Writing([1, 2, 3]), Ct);

        await Assert.ThrowsAsync<ValidationException>(() => downloads.ReadAsync(id, 1, Ct));
    }

    [Fact]
    public async Task An_aborted_download_is_deleted_and_cannot_be_read()
    {
        using var downloads = new AgentDownloads(_folder);
        var (id, _) = await downloads.BeginAsync(Writing([1, 2, 3]), Ct);

        await downloads.AbortAsync(id);
        await downloads.AbortAsync(id);

        await Assert.ThrowsAsync<ValidationException>(() => downloads.ReadAsync(id, 0, Ct));
        Assert.Empty(FilesOnDisk());
    }

    [Fact]
    public async Task A_download_still_filling_when_the_agent_shuts_down_is_not_kept()
    {
        var downloads = new AgentDownloads(_folder);
        var filling = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var begin = downloads.BeginAsync(
            async (destination, ct) =>
            {
                await destination.WriteAsync(new byte[] { 1, 2, 3 }, ct);
                filling.SetResult();
                await release.Task;
            },
            Ct);
        await filling.Task;

        downloads.Dispose();
        release.SetResult();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => begin);
        Assert.Equal(0, downloads.Count);
        Assert.Empty(FilesOnDisk());
    }

    [Fact]
    public async Task A_download_left_unread_is_discarded_without_another_one()
    {
        var time = new ManualTimeProvider();
        using var downloads = new AgentDownloads(_folder, idleTimeout: TimeSpan.FromMinutes(10), timeProvider: time);
        await downloads.BeginAsync(Writing([1, 2, 3]), Ct);

        time.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(1, downloads.Count);
        time.Advance(TimeSpan.FromMinutes(3));

        Assert.Equal(0, downloads.Count);
        Assert.Empty(FilesOnDisk());
    }

    [Fact]
    public async Task Downloads_over_the_limit_are_refused_before_the_printer_is_read_until_another_ends()
    {
        using var downloads = new AgentDownloads(_folder);
        await Assert.ThrowsAsync<IOException>(() => downloads.BeginAsync((_, _) => throw new IOException("cut off"), Ct));
        var held = new List<Guid>();
        for (var i = 0; i < 8; i++)
        {
            held.Add((await downloads.BeginAsync(Writing([1]), Ct)).DownloadId);
        }

        var filled = false;
        await Assert.ThrowsAsync<ValidationException>(() => downloads.BeginAsync(
            (_, _) =>
            {
                filled = true;
                return Task.CompletedTask;
            },
            Ct));
        Assert.False(filled);

        await ReadToEndAsync(downloads, held[0]);
        await downloads.BeginAsync(Writing([1]), Ct);
        await Assert.ThrowsAsync<ValidationException>(() => downloads.BeginAsync(Writing([1]), Ct));
    }

    [Fact]
    public async Task Pieces_asked_for_together_are_answered_in_any_order_and_once()
    {
        using var downloads = new AgentDownloads(_folder);
        var content = Enumerable.Range(0, (3 * AgentDownloads.MaxChunkSize) + 5).Select(i => (byte)(i / 251)).ToArray();
        var (id, _) = await downloads.BeginAsync(Writing(content), Ct);

        var third = await downloads.ReadAsync(id, 2, Ct);
        var second = await downloads.ReadAsync(id, 1, Ct);
        await Assert.ThrowsAsync<ValidationException>(() => downloads.ReadAsync(id, 1, Ct));
        var last = await downloads.ReadAsync(id, 3, Ct);

        // The end would discard the piece that was not read yet.
        await Assert.ThrowsAsync<ValidationException>(() => downloads.ReadAsync(id, 4, Ct));
        var first = await downloads.ReadAsync(id, 0, Ct);

        Assert.Equal(content, first.Concat(second).Concat(third).Concat(last));
        Assert.Empty(await downloads.ReadAsync(id, 4, Ct));
        Assert.Equal(0, downloads.Count);
    }

    [Fact]
    public async Task A_piece_too_far_ahead_is_refused()
    {
        using var downloads = new AgentDownloads(_folder);
        var (id, _) = await downloads.BeginAsync(Writing(new byte[10 * AgentDownloads.MaxChunkSize]), Ct);

        await downloads.ReadAsync(id, 7, Ct);

        await Assert.ThrowsAsync<ValidationException>(() => downloads.ReadAsync(id, 8, Ct));
        await Assert.ThrowsAsync<ValidationException>(() => downloads.ReadAsync(id, -1, Ct));
    }

    [Fact]
    public async Task A_download_left_unread_is_discarded_when_the_next_one_starts()
    {
        var time = new ManualTime();
        using var downloads = new AgentDownloads(_folder, idleTimeout: TimeSpan.FromMinutes(10), timeProvider: time);
        var (left, _) = await downloads.BeginAsync(Writing([1, 2, 3]), Ct);

        time.Now += TimeSpan.FromMinutes(11);
        var (next, _) = await downloads.BeginAsync(Writing([4]), Ct);

        await Assert.ThrowsAsync<ValidationException>(() => downloads.ReadAsync(left, 0, Ct));
        Assert.Equal(new byte[] { 4 }, await ReadToEndAsync(downloads, next));
    }
}
