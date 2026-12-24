using OctaGrid.Protocol.AgentLink.Requests;

namespace OctaGrid.Application.Agents;

/// <summary>Sends file content to an agent in pieces, the only way content can cross the link.</summary>
public static class AgentLinkUploads
{
    // More would keep a slow connection from delivering a piece before its deadline.
    private const int ChunksInFlight = 8;

    /// <summary>Tells the agent to discard an upload that will not be used. Never throws: it is cleanup.</summary>
    public static async Task AbortQuietlyAsync(IAgentLink link, Guid agentId, Guid uploadId)
    {
        try
        {
            await link.SendAsync(agentId, new AbortUploadRequest(uploadId), CancellationToken.None);
        }
        catch (Exception)
        {
            // The agent discards abandoned uploads by itself after a while, so a failed abort only delays that.
        }
    }

    /// <summary>
    /// Uploads a stream to an agent, with several pieces under way at once when the agent takes them. The upload stays on
    /// the agent until a request uses it (for example <see cref="StorePrinterFileRequest"/> or
    /// <see cref="InstallExtensionRequest"/>). When sending fails or is cancelled, the agent is told to discard what it
    /// received.
    /// </summary>
    /// <param name="link">The link to the agent.</param>
    /// <param name="agentId">The agent that receives the content.</param>
    /// <param name="content">The content, read from its current position to the end.</param>
    /// <param name="cancellationToken">Cancels the upload.</param>
    /// <returns>The id to pass to the request that uses the upload.</returns>
    public static async Task<Guid> UploadAsync(this IAgentLink link, Guid agentId, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(content);

        long? length = content.CanSeek ? content.Length - content.Position : null;
        var started = await link.SendAsync(agentId, new BeginUploadRequest(length, ChunksInFlight), cancellationToken);
        var chunksInFlight = Math.Clamp(started.ChunksInFlight, 1, ChunksInFlight);
        var underWay = new Queue<Task>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            var buffer = new byte[started.MaxChunkSize];
            var sequence = 0;
            int read;
            while ((read = await content.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, stop.Token)) > 0)
            {
                // Each piece gets its own array: the in-process link hands it over without copying.
                underWay.Enqueue(SendAsync(new UploadChunkRequest(started.UploadId, sequence++, buffer[..read])));
                if (underWay.Count == chunksInFlight)
                {
                    await underWay.Dequeue();
                }
            }

            while (underWay.TryDequeue(out var piece))
            {
                await piece;
            }

            return started.UploadId;
        }
        catch (Exception ex)
        {
            await stop.CancelAsync();
            await Task.WhenAll(underWay).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await AbortQuietlyAsync(link, agentId, started.UploadId);
            if (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested
                && underWay.FirstOrDefault(p => p.IsFaulted) is { } failed)
            {
                await failed;
            }

            throw;
        }

        // A piece that fails also ends a read that waits for more content, and the other pieces.
        async Task SendAsync(UploadChunkRequest piece)
        {
            try
            {
                await link.SendAsync(agentId, piece, stop.Token);
            }
            catch
            {
                await stop.CancelAsync();
                throw;
            }
        }
    }
}
