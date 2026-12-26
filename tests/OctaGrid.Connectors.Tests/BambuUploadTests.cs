using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Tests;

public class BambuUploadTests
{
    private const string Name = "part.gcode.3mf";

    private readonly Dictionary<string, byte[]> _files = [with(StringComparer.Ordinal)];
    private readonly List<FakeCard> _cards = [];
    private Action<FakeCard>? _setUp;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private BambuFtpPool<IBambuCard> Pool() => new(
        _ =>
        {
            var card = new FakeCard(_files);
            _setUp?.Invoke(card);
            _cards.Add(card);
            return Task.FromResult<IBambuCard>(card);
        },
        _ => true,
        _ => Task.CompletedTask);

    private static MemoryStream Content(string text = "sliced") => new(Encoding.UTF8.GetBytes(text));

    private static Task Upload(BambuFtpPool<IBambuCard> pool, Stream content, string name = Name, CancellationToken? token = null) =>
        BambuUpload.RunAsync(pool, card => card, content, name, NullLogger.Instance, token ?? Token);

    private string Stored(string path = "/" + Name) => Encoding.UTF8.GetString(_files[path]);

    [Fact]
    public async Task Deleting_removes_the_file_from_the_cards_root()
    {
        _files["/" + Name] = "old"u8.ToArray();
        _files["/other.gcode.3mf"] = "keep"u8.ToArray();

        await BambuUpload.DeleteAsync(Pool(), card => card, Name, NullLogger.Instance, Token);

        Assert.Equal(["/other.gcode.3mf"], _files.Keys);
    }

    [Fact]
    public async Task Deleting_a_file_the_card_does_not_have_fails_as_not_found()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => BambuUpload.DeleteAsync(Pool(), card => card, Name, NullLogger.Instance, Token));
    }

    [Theory]
    [InlineData("")]
    [InlineData("cache/part.gcode.3mf")]
    [InlineData("..\\part.gcode.3mf")]
    public async Task Only_a_file_in_the_cards_root_can_be_deleted(string name)
    {
        _files["/" + Name] = "old"u8.ToArray();

        await Assert.ThrowsAsync<ValidationException>(() => BambuUpload.DeleteAsync(Pool(), card => card, name, NullLogger.Instance, Token));
        Assert.Single(_files);
    }

    [Fact]
    public async Task A_delete_the_card_refuses_fails_as_storage_unavailable()
    {
        _files["/" + Name] = "old"u8.ToArray();
        _setUp = card => card.RefusesDelete = true;

        await Assert.ThrowsAsync<StorageUnavailableException>(() => BambuUpload.DeleteAsync(Pool(), card => card, Name, NullLogger.Instance, Token));
        Assert.Single(_files);
    }

    [Fact]
    public async Task The_file_gets_its_name_only_once_all_of_it_arrived()
    {
        _files["/" + Name] = "old"u8.ToArray();
        string? whileSending = null;
        _setUp = card => card.Sending = path => whileSending = path;

        await Upload(Pool(), Content());

        Assert.EndsWith(".part", whileSending, StringComparison.Ordinal);
        Assert.Equal("sliced", Stored());
        Assert.Single(_files);
    }

    [Theory]
    [InlineData("connection lost")]
    [InlineData("cut short")]
    [InlineData("not renamed")]
    public async Task A_failed_upload_leaves_no_part_and_keeps_the_old_file(string failure)
    {
        _files["/" + Name] = "old"u8.ToArray();
        _setUp = card =>
        {
            card.FailsSending = failure == "connection lost" ? new IOException("The connection was closed.") : null;
            card.CutsShort = failure == "cut short";
            card.RefusesRename = failure == "not renamed";
        };

        var error = await Assert.ThrowsAsync<StorageUnavailableException>(() => Upload(Pool(), Content()));

        Assert.Contains(Name, error.Message, StringComparison.Ordinal);
        Assert.Equal("old", Stored());
        Assert.Single(_files);
    }

    [Fact]
    public async Task A_card_that_does_not_rename_over_a_file_still_gets_the_new_one()
    {
        _files["/" + Name] = "old"u8.ToArray();
        _setUp = card => card.RefusesRenameOverFile = true;

        await Upload(Pool(), Content());

        Assert.Equal("sliced", Stored());
        Assert.Single(_files);
    }

    [Fact]
    public async Task A_replacement_the_card_refuses_twice_keeps_the_old_file_and_leaves_no_part()
    {
        _files["/" + Name] = "old"u8.ToArray();
        _setUp = card =>
        {
            card.RefusesRenameOverFile = true;
            card.RefusedRenamesInto = ("/" + Name, 2);
        };

        await Assert.ThrowsAsync<StorageUnavailableException>(() => Upload(Pool(), Content()));

        Assert.Equal("old", Stored());
        Assert.Single(_files);
    }

    [Fact]
    public async Task A_cancelled_upload_leaves_nothing_behind()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        _setUp = card => card.Sending = _ => cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Upload(Pool(), Content(), token: cancel.Token));

        Assert.Empty(_files);
    }

    [Fact]
    public async Task A_connection_the_printer_dropped_meanwhile_is_replaced_and_all_of_the_file_is_sent_again()
    {
        var pool = Pool();
        await Upload(pool, Content(), "first.3mf");
        _cards[0].FailsSending = new IOException("The connection was closed.");

        await Upload(pool, Content());

        Assert.Equal(2, _cards.Count);
        Assert.Equal("sliced", Stored());
        Assert.Equal(2, _files.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".3mf")]
    [InlineData("part.gcode")]
    [InlineData("../part.3mf")]
    [InlineData("folder\\part.3mf")]
    [InlineData("pa\nrt.3mf")]
    [InlineData("part?.3mf")]
    [InlineData(" part.3mf")]
    public async Task A_name_the_card_cannot_take_is_refused_before_anything_is_sent(string name)
    {
        await Assert.ThrowsAsync<ValidationException>(() => Upload(Pool(), Content(), name));

        Assert.Empty(_cards);
    }

    [Fact]
    public async Task A_name_longer_than_the_card_allows_is_refused()
    {
        var name = new string('я', 130) + ".3mf";

        await Assert.ThrowsAsync<ValidationException>(() => Upload(Pool(), Content(), name));

        Assert.Empty(_cards);
    }

    [Fact]
    public async Task The_file_an_upload_would_replace_is_found()
    {
        _files["/" + Name] = "old"u8.ToArray();

        Assert.Equal((Name, 3), await Find(Name));
        Assert.Null(await Find("other.3mf"));
        await Assert.ThrowsAsync<ValidationException>(() => Find("../part.3mf"));
    }

    [Fact]
    public async Task A_file_whose_name_differs_only_in_case_is_found_under_its_own_name()
    {
        _files["/PART.3MF"] = "old"u8.ToArray();

        Assert.Equal(("PART.3MF", 3), await Find("part.3mf"));
    }

    [Fact]
    public async Task A_file_with_exactly_this_name_comes_before_one_that_differs_in_case()
    {
        _files["/PART.3MF"] = "other"u8.ToArray();
        _files["/part.3mf"] = "old"u8.ToArray();

        Assert.Equal(("part.3mf", 3), await Find("part.3mf"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("550 Permission denied.")]
    [InlineData("226 Transfer done (but failed to open directory).")]
    public async Task A_real_client_does_not_take_a_refused_read_for_a_missing_file(string? refusedListing)
    {
        await using var server = new FakeFtpServer(new byte[5]) { RefusedListing = refusedListing };
        await using var pool = BambuFtpPool.Create(server.CreateClient);
        Task<(string Name, long Size)?> FindOnServer() => BambuUpload.FindAsync(
            pool, client => new BambuFtpCard(client), FakeFtpServer.FileName, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, Token);

        if (refusedListing is not null)
        {
            await Assert.ThrowsAsync<StorageUnavailableException>(FindOnServer);
        }
        else
        {
            Assert.Equal((FakeFtpServer.FileName, 5), await FindOnServer());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_card_that_cannot_tell_is_not_taken_for_one_without_the_file(bool failsLooking)
    {
        _files["/" + Name] = "old"u8.ToArray();
        _setUp = card =>
        {
            card.FailsLooking = failsLooking;
            card.HidesSize = !failsLooking;
        };

        await Assert.ThrowsAsync<StorageUnavailableException>(() => Find(Name));
    }

    private Task<(string Name, long Size)?> Find(string name) =>
        BambuUpload.FindAsync(Pool(), card => card, name, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, Token);

    [Fact]
    public async Task Without_an_access_code_nothing_is_uploaded()
    {
        await using var client = new MqttClient(new PrinterProfile(Guid.NewGuid(), BambuLabConnector.Id, new Dictionary<string, string>()));

        await Assert.ThrowsAsync<NotFoundException>(() => client.UploadFileAsync(Content(), Name, Token));
    }

    private sealed class FakeCard : IBambuCard
    {
        private readonly Dictionary<string, byte[]> _files;

        public FakeCard(Dictionary<string, byte[]> files) => _files = files;

        public Action<string>? Sending { get; set; }

        public Exception? FailsSending { get; set; }

        public bool CutsShort { get; set; }

        public bool RefusesRename { get; set; }

        public bool RefusesRenameOverFile { get; set; }

        /// <summary>The first renames to a path that fail.</summary>
        public (string Path, int Count) RefusedRenamesInto { get; set; }

        public bool RefusesDelete { get; set; }

        public bool FailsLooking { get; set; }

        /// <summary>Answers -1 for a size, as the FTP client does when the printer does not report one.</summary>
        public bool HidesSize { get; set; }

        public Task DeleteIfExistsAsync(string path, CancellationToken cancellationToken)
        {
            if (RefusesDelete)
            {
                throw new IOException("The delete was refused.");
            }

            _files.Remove(path);
            return Task.CompletedTask;
        }

        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) =>
            FailsLooking ? throw new IOException("The connection was closed.") : Task.FromResult(_files.ContainsKey(path));

        public Task<IReadOnlyList<(string Name, long Size)>> ListAsync(CancellationToken cancellationToken) =>
            FailsLooking
                ? throw new IOException("The connection was closed.")
                : Task.FromResult<IReadOnlyList<(string, long)>>([.. _files.Select(f => (f.Key.TrimStart('/'), HidesSize ? -1 : (long)f.Value.Length))]);

        public async Task SendAsync(Stream content, string path, CancellationToken cancellationToken)
        {
            using var received = new MemoryStream();
            await content.CopyToAsync(received, cancellationToken);
            var bytes = received.ToArray();

            // A transfer that stops leaves what had arrived.
            _files[path] = CutsShort || FailsSending is not null ? bytes[..^1] : bytes;
            Sending?.Invoke(path);
            cancellationToken.ThrowIfCancellationRequested();
            if (FailsSending is { } failure)
            {
                throw failure;
            }
        }

        public Task<long> SizeAsync(string path, CancellationToken cancellationToken) => Task.FromResult(HidesSize ? -1 : (long)_files[path].Length);

        public Task RenameAsync(string from, string to, CancellationToken cancellationToken)
        {
            if (to == RefusedRenamesInto.Path && RefusedRenamesInto.Count > 0)
            {
                RefusedRenamesInto = (to, RefusedRenamesInto.Count - 1);
                throw new IOException("The rename was refused.");
            }

            if (RefusesRename || (RefusesRenameOverFile && _files.ContainsKey(to)))
            {
                throw new IOException("The rename was refused.");
            }

            _files[to] = _files[from];
            _files.Remove(from);
            return Task.CompletedTask;
        }
    }
}
