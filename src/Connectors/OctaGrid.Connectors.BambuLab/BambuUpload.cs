using System.Text;
using FluentFTP;
using FluentFTP.Exceptions;
using Microsoft.Extensions.Logging;
using OctaGrid.Extensions.Models.Exceptions;
using StorageUnavailableException = OctaGrid.Extensions.Models.Exceptions.StorageUnavailableException;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>What an upload does on the printer's SD card; paths are in the card's root.</summary>
internal interface IBambuCard
{
    Task DeleteIfExistsAsync(string path, CancellationToken cancellationToken);

    Task SendAsync(Stream content, string path, CancellationToken cancellationToken);

    /// <summary>The size of a file in bytes.</summary>
    Task<long> SizeAsync(string path, CancellationToken cancellationToken);

    /// <summary>Renames a file, replacing one that has the new name.</summary>
    Task RenameAsync(string from, string to, CancellationToken cancellationToken);
}

/// <summary><see cref="IBambuCard"/> over one FTPS connection.</summary>
internal sealed class BambuFtpCard : IBambuCard
{
    private readonly AsyncFtpClient _client;

    public BambuFtpCard(AsyncFtpClient client) => _client = client;

    public async Task DeleteIfExistsAsync(string path, CancellationToken cancellationToken)
    {
        if (await _client.FileExists(path, cancellationToken))
        {
            await _client.DeleteFile(path, cancellationToken);
        }
    }

    public async Task SendAsync(Stream content, string path, CancellationToken cancellationToken)
    {
        var status = await _client.UploadStream(content, path, FtpRemoteExists.Overwrite, token: cancellationToken);
        if (status != FtpStatus.Success)
        {
            throw new IOException($"The upload ended with status {status}.");
        }
    }

    public Task<long> SizeAsync(string path, CancellationToken cancellationToken) => _client.GetFileSize(path, -1, cancellationToken);

    public async Task RenameAsync(string from, string to, CancellationToken cancellationToken)
    {
        try
        {
            await _client.Rename(from, to, cancellationToken);
        }
        catch (FtpCommandException) when (!cancellationToken.IsCancellationRequested)
        {
            // Not every card's file system renames over a file; only then is the old one removed first.
            if (!await _client.FileExists(to, cancellationToken))
            {
                throw;
            }

            await _client.DeleteFile(to, cancellationToken);
            await _client.Rename(from, to, cancellationToken);
        }
    }
}

/// <summary>
/// Uploads a file to the card's root, the only place a print can be started from. It is sent under a name nothing
/// can print and renamed once all of it arrived, so a failed or cancelled upload leaves no file that looks printable.
/// </summary>
internal static class BambuUpload
{
    // A conservative bound for a name on the card's file system.
    private const int MaxNameBytes = 255;

    private static readonly TimeSpan CleanUpTimeout = TimeSpan.FromSeconds(10);

    /// <exception cref="ValidationException">The name is not one the printer can take.</exception>
    /// <exception cref="StorageUnavailableException">The file did not arrive.</exception>
    public static async Task RunAsync<TClient>(
        BambuFtpPool<TClient> pool,
        Func<TClient, IBambuCard> card,
        Stream content,
        string fileName,
        ILogger logger,
        CancellationToken cancellationToken)
        where TClient : class
    {
        Check(fileName);

        var part = $"/octagrid-{Guid.NewGuid():N}.part";
        long? start = content.CanSeek ? content.Position : null;
        var attempted = false;
        try
        {
            await pool.RunAsync(async client =>
            {
                var sd = card(client);

                // The first command, so that a kept connection the printer dropped fails before any content is read.
                await sd.DeleteIfExistsAsync(part, cancellationToken);
                if (attempted)
                {
                    content.Position = start ?? throw new IOException("The content cannot be read again.");
                }

                attempted = true;
                await sd.SendAsync(content, part, cancellationToken);

                if (start is { } from)
                {
                    var expected = content.Length - from;
                    var arrived = await sd.SizeAsync(part, cancellationToken);
                    if (arrived != expected)
                    {
                        throw new IOException($"The printer has {arrived} of {expected} bytes.");
                    }
                }

                await sd.RenameAsync(part, "/" + fileName, cancellationToken);
                return true;
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            await RemoveQuietlyAsync(pool, card, part, logger);
            if (cancellationToken.IsCancellationRequested || ex is AppException)
            {
                throw;
            }

            logger.LogWarning(ex, "Failed to upload '{FileName}' to the printer's SD card", fileName);
            throw new StorageUnavailableException(IsCardFull(ex)
                ? $"\"{fileName}\" could not be uploaded because the printer's SD card is full."
                : $"\"{fileName}\" could not be uploaded. Check that the printer is on and its SD card has free space, then try again.");
        }
    }

    private static void Check(string fileName)
    {
        if (string.IsNullOrEmpty(fileName)
            || !fileName.EndsWith(".3mf", StringComparison.OrdinalIgnoreCase)
            || fileName.Length == ".3mf".Length)
        {
            throw new ValidationException("fileName", "Bambu Lab printers can only receive .3mf files.");
        }

        if (fileName.IndexOfAny(['/', '\\', '<', '>', ':', '"', '|', '?', '*']) >= 0
            || fileName.Any(char.IsControl)
            || char.IsWhiteSpace(fileName[0])
            || Encoding.UTF8.GetByteCount(fileName) > MaxNameBytes)
        {
            throw new ValidationException("fileName", "The printer's SD card cannot store a file with this name. Rename it and try again.");
        }
    }

    private static async Task RemoveQuietlyAsync<TClient>(
        BambuFtpPool<TClient> pool, Func<TClient, IBambuCard> card, string path, ILogger logger)
        where TClient : class
    {
        // Its own time limit: the upload's token may be what ended it.
        using var timeout = new CancellationTokenSource(CleanUpTimeout);
        try
        {
            await pool.RunAsync(async client =>
            {
                await card(client).DeleteIfExistsAsync(path, timeout.Token);
                return true;
            }, timeout.Token);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not remove the unfinished upload '{Path}'", path);
        }
    }

    // 452 and 552 are FTP's "insufficient storage" and "exceeded storage allocation".
    private static bool IsCardFull(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is FtpCommandException { CompletionCode: "452" or "552" })
            {
                return true;
            }
        }

        return false;
    }
}
