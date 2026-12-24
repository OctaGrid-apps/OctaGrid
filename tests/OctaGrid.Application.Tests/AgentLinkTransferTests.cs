using OctaGrid.Application.Agents;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Agents;

namespace OctaGrid.Application.Tests;

/// <summary>A transfer keeps several pieces under way, so the time of a round trip is not paid for each of them.</summary>
public sealed class AgentLinkTransferTests
{
    private const int ChunkSize = 4;

    private static readonly Guid AgentId = Guid.NewGuid();
    private static readonly byte[] Content = Enumerable.Range(0, (20 * ChunkSize) + 1).Select(i => (byte)i).ToArray();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_upload_sends_as_many_pieces_at_once_as_the_agent_takes_and_no_more()
    {
        var link = new HeldLink { ChunksInFlight = 5 };

        var upload = link.UploadAsync(AgentId, new MemoryStream(Content), Ct);
        Assert.Equal(5, link.Waiting.Count);
        link.Answer(link.Waiting[0]);
        Assert.Equal([1, 2, 3, 4, 5], link.Waiting);
        link.AnswerAll();

        Assert.Equal(link.TransferId, await upload);
        Assert.Equal(Content, link.Received.OrderBy(p => p.Key).SelectMany(p => p.Value));
        Assert.Equal(5, link.MostWaiting);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(0, 1)]
    [InlineData(int.MaxValue, 8)]
    public async Task An_upload_bounds_what_the_agent_says_it_takes(int offered, int expected)
    {
        var link = new HeldLink { ChunksInFlight = offered };

        var upload = link.UploadAsync(AgentId, new MemoryStream(Content), Ct);
        Assert.Equal(expected, link.Waiting.Count);
        link.AnswerAll();
        await upload;

        Assert.Equal(expected, link.MostWaiting);
    }

    [Fact]
    public async Task A_refused_piece_ends_the_upload_with_its_reason_and_stops_the_others()
    {
        var link = new HeldLink { ChunksInFlight = 5 };
        var upload = link.UploadAsync(AgentId, new MemoryStream(Content), Ct);

        link.Refuse(0);

        var error = await Assert.ThrowsAsync<ValidationException>(() => upload);
        Assert.Contains("refused", error.Message);
        Assert.Empty(link.Waiting);
        Assert.True(link.Aborted);
    }

    [Fact]
    public async Task A_refused_piece_ends_the_upload_also_while_the_content_does_not_come()
    {
        var link = new HeldLink { ChunksInFlight = 5 };
        var upload = link.UploadAsync(AgentId, new StalledStream(Content[..(2 * ChunkSize)]), Ct);
        Assert.Equal([0, 1], link.Waiting);

        link.Refuse(1);

        await Assert.ThrowsAsync<ValidationException>(() => upload.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.True(link.Aborted);
    }

    [Fact]
    public async Task A_cancelled_upload_is_discarded_once_no_piece_is_under_way()
    {
        var link = new HeldLink { ChunksInFlight = 5 };
        using var stop = new CancellationTokenSource();
        var upload = link.UploadAsync(AgentId, new MemoryStream(Content), stop.Token);

        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => upload);
        Assert.Equal(0, link.WaitingWhenAborted);
    }

    [Fact]
    public async Task A_download_asks_for_pieces_ahead_but_never_past_the_end()
    {
        var link = new HeldLink { ChunksInFlight = 8 };
        await using var stream = await link.DownloadAsync(AgentId, new DownloadPrinterFileRequest(Guid.NewGuid(), "a.gcode"), Ct);

        using var copy = new MemoryStream();
        var reading = stream.CopyToAsync(copy, Ct);
        Assert.Equal(8, link.Waiting.Count);
        link.Answer(3);
        link.Answer(0);
        link.AnswerAll();
        await reading;

        Assert.Equal(Content, copy.ToArray());
        Assert.Equal(8, link.MostWaiting);
        // 21 pieces, and the empty one that ends it, asked for on its own.
        Assert.Equal(22, link.Asked);
        Assert.True(link.EndWasAskedAlone);
        Assert.False(link.Aborted);
    }

    [Fact]
    public async Task A_download_with_pieces_of_unknown_size_is_read_one_at_a_time()
    {
        var link = new HeldLink { ChunksInFlight = 8, StatedChunkSize = 0 };
        await using var stream = await link.DownloadAsync(AgentId, new DownloadPrinterFileRequest(Guid.NewGuid(), "a.gcode"), Ct);

        using var copy = new MemoryStream();
        var reading = stream.CopyToAsync(copy, Ct);
        link.AnswerAll();
        await reading;

        Assert.Equal(Content, copy.ToArray());
        Assert.Equal(1, link.MostWaiting);
    }

    [Fact]
    public async Task A_cancelled_read_can_be_repeated_without_losing_a_piece()
    {
        var link = new HeldLink { ChunksInFlight = 8 };
        await using var stream = await link.DownloadAsync(AgentId, new DownloadPrinterFileRequest(Guid.NewGuid(), "a.gcode"), Ct);
        using var stop = new CancellationTokenSource();
        var read = stream.ReadAsync(new byte[ChunkSize], stop.Token).AsTask();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);

        using var copy = new MemoryStream();
        var reading = stream.CopyToAsync(copy, Ct);
        link.AnswerAll();
        await reading;

        Assert.Equal(Content, copy.ToArray());
    }

    [Fact]
    public async Task A_download_closed_early_stops_the_pieces_under_way_and_is_discarded()
    {
        var link = new HeldLink { ChunksInFlight = 8 };
        var stream = await link.DownloadAsync(AgentId, new DownloadPrinterFileRequest(Guid.NewGuid(), "a.gcode"), Ct);
        var read = stream.ReadAsync(new byte[1], Ct).AsTask();
        link.Answer(0);
        await read;

        await stream.DisposeAsync();

        Assert.Empty(link.Waiting);
        Assert.True(link.Aborted);
    }

    [Fact]
    public async Task A_refused_piece_fails_the_read_that_needs_it_and_every_one_after()
    {
        var link = new HeldLink { ChunksInFlight = 8 };
        await using var stream = await link.DownloadAsync(AgentId, new DownloadPrinterFileRequest(Guid.NewGuid(), "a.gcode"), Ct);
        var first = stream.ReadAsync(new byte[ChunkSize], Ct).AsTask();
        link.Refuse(1);
        link.Answer(0);

        Assert.Equal(ChunkSize, await first);
        await Assert.ThrowsAsync<ValidationException>(() => stream.ReadAsync(new byte[ChunkSize], Ct).AsTask());
        await Assert.ThrowsAsync<ValidationException>(() => stream.ReadAsync(new byte[ChunkSize], Ct).AsTask());
    }

    /// <summary>Content whose end never comes, like that of a sender that went silent.</summary>
    private sealed class StalledStream : MemoryStream
    {
        public StalledStream(byte[] content)
            : base(content)
        {
        }

        public override bool CanSeek => false;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == Length)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    /// <summary>
    /// A link whose pieces wait until the test answers them. Continuations run on the test's thread, so what an answer
    /// leads to has happened when it returns.
    /// </summary>
    private sealed class HeldLink : IAgentLink
    {
        private readonly SortedDictionary<int, (TaskCompletionSource<AgentReply> Answer, AgentReply Reply)> _waiting = [];

        public required int ChunksInFlight { get; init; }

        public int StatedChunkSize { get; init; } = ChunkSize;

        public Guid TransferId { get; } = Guid.NewGuid();

        public bool Aborted => WaitingWhenAborted is not null;

        public int? WaitingWhenAborted { get; private set; }

        public int Asked { get; private set; }

        public bool EndWasAskedAlone { get; private set; }

        public int MostWaiting { get; private set; }

        public Dictionary<int, byte[]> Received { get; } = [];

        public IReadOnlyList<int> Waiting => [.. _waiting.Keys];

        public void Answer(int sequence)
        {
            var (answer, reply) = _waiting[sequence];
            _waiting.Remove(sequence);
            answer.TrySetResult(reply);
        }

        public void AnswerAll()
        {
            while (_waiting.Count > 0)
            {
                Answer(_waiting.Keys.First());
            }
        }

        public void Refuse(int sequence)
        {
            var (answer, _) = _waiting[sequence];
            _waiting.Remove(sequence);
            answer.TrySetException(new ValidationException("piece", "The agent refused the piece."));
        }

        public AgentConnectionState GetConnectionState(Guid agentId) => AgentConnectionState.Online;

        public AgentNotificationSubscription Subscribe(AgentNotificationChannel channel) => throw new NotSupportedException();

        public async Task<TReply> SendAsync<TReply>(Guid agentId, AgentRequest<TReply> request, CancellationToken cancellationToken)
            where TReply : AgentReply
        {
            switch ((AgentRequest)request)
            {
                case BeginUploadRequest:
                    return (TReply)(AgentReply)new UploadStartedReply(TransferId, ChunkSize, ChunksInFlight);
                case DownloadPrinterFileRequest:
                    return (TReply)(AgentReply)new DownloadStartedReply(TransferId, Content.Length, StatedChunkSize, ChunksInFlight);
                case AbortUploadRequest or AbortDownloadRequest:
                    WaitingWhenAborted = _waiting.Count;
                    return (TReply)(AgentReply)new AgentAck();
                case UploadChunkRequest r:
                    Received.Add(r.Sequence, r.Data);
                    return (TReply)await Hold(r.Sequence, new AgentAck(), cancellationToken);
                case DownloadChunkRequest r:
                    Asked++;
                    var piece = Content.Skip(r.Sequence * ChunkSize).Take(ChunkSize).ToArray();
                    EndWasAskedAlone |= piece.Length == 0 && _waiting.Count == 0;
                    return (TReply)await Hold(r.Sequence, new DownloadChunkReply(piece), cancellationToken);
                default:
                    throw new NotSupportedException();
            }
        }

        private async Task<AgentReply> Hold(int sequence, AgentReply reply, CancellationToken cancellationToken)
        {
            var answer = new TaskCompletionSource<AgentReply>();
            _waiting.Add(sequence, (answer, reply));
            MostWaiting = Math.Max(MostWaiting, _waiting.Count);
            await using var stop = cancellationToken.Register(() =>
            {
                _waiting.Remove(sequence);
                answer.TrySetCanceled(cancellationToken);
            });
            return await answer.Task;
        }
    }
}
