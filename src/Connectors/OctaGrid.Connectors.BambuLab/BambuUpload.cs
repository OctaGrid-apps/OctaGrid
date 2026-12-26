using System.Text;
using FluentFTP;
using FluentFTP.Exceptions;
using Microsoft.Extensions.Logging;
using OctaGrid.Extensions.Models.Exceptions;
using StorageUnavailableException = OctaGrid.Extensions.Models.Exceptions.StorageUnavailableException;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>What an upload or a delete does on the printer's SD card; paths are in the card's root.</summary>
internal interface IBambuCard
{
    Task DeleteIfExistsAsync(string path, CancellationToken cancellationToken);

    Task SendAsync(Stream content, string path, CancellationToken cancellationToken);

    /// <summary>The size of a file in bytes.</summary>
    Task<long> SizeAsync(string path, CancellationToken cancellationToken);

    /// <summary>Whether the card has the file. False as well when the card refuses to be read.</summary>
    Task<bool> ExistsAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// The files in the card's root. Fails when the server says that it could not open the folder. A read that breaks off
    /// later may look like a shorter listing.
    /// </summary>
    Task<IReadOnlyList<(string Name, long Size)>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Renames a file. A card may refuse when a file has the new name already.</summary>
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

    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) => _client.FileExists(path, cancellationToken);

    public async Task<IReadOnlyList<(string Name, long Size)>> ListAsync(CancellationToken cancellationToken)
    {
        var listing = await _client.GetListing("/", cancellationToken);

        // FluentFTP gives an empty listing when the server refuses one; only the reply tells. vsftpd, which the printers
        // run, refuses with a success code: "226 Transfer done (but failed to open directory)."
        var reply = _client.LastReply;
        return !reply.Success || reply.Message?.Contains("failed to open", StringComparison.OrdinalIgnoreCase) == true
            ? throw new FtpCommandException(reply.Code, reply.Message)
            : [.. listing.Where(i => i.Type == FtpObjectType.File).Select(i => (i.Name, i.Size))];
    }

    public Task RenameAsync(string from, string to, CancellationToken cancellationToken) => _client.Rename(from, to, cancellationToken);
}

/// <summary>
/// Uploads a file to the card's root, the only place a print can be started from. It is sent under a name nothing
/// can print and renamed once all of it arrived, so a failed or cancelled upload leaves no file that looks printable.
/// Also deletes such files.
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

                await ReplaceAsync(sd, part, "/" + fileName, logger, cancellationToken);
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

    /// <summary>The file an upload of this name would replace, as the card names it; null when the card has none.</summary>
    /// <exception cref="ValidationException">The name is not one the printer can take.</exception>
    /// <exception cref="StorageUnavailableException">The card could not be read.</exception>
    public static async Task<(string Name, long Size)?> FindAsync<TClient>(
        BambuFtpPool<TClient> pool,
        Func<TClient, IBambuCard> card,
        string fileName,
        ILogger logger,
        CancellationToken cancellationToken)
        where TClient : class
    {
        Check(fileName);

        var path = "/" + fileName;
        try
        {
            return await pool.RunAsync<(string Name, long Size)?>(async client =>
            {
                var sd = card(client);
                var file = Named(await sd.ListAsync(cancellationToken), fileName);

                // The listing may spell a name with other letters than ASCII differently.
                if (file is null && await sd.ExistsAsync(path, cancellationToken))
                {
                    file = (fileName, await sd.SizeAsync(path, cancellationToken));
                }

                return file is { Size: < 0 } ? throw new IOException("The printer did not report the file's size.") : file;
            }, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is not AppException)
        {
            logger.LogWarning(ex, "Failed to look for '{FileName}' on the printer's SD card", fileName);
            throw new StorageUnavailableException(
                $"OctaGrid could not check whether the printer already has \"{fileName}\". Check that the printer is on, then try again.");
        }
    }

    /// <exception cref="ValidationException">The name is not a .3mf file in the card's root.</exception>
    /// <exception cref="NotFoundException">The card has no such file.</exception>
    /// <exception cref="StorageUnavailableException">The file could not be deleted.</exception>
    public static async Task DeleteAsync<TClient>(
        BambuFtpPool<TClient> pool,
        Func<TClient, IBambuCard> card,
        string fileName,
        ILogger logger,
        CancellationToken cancellationToken)
        where TClient : class
    {
        var name = fileName?.Trim() ?? string.Empty;
        if (name.Length == 0
            || name.IndexOfAny(['/', '\\']) >= 0
            || name.Any(char.IsControl)
            || !name.EndsWith(".3mf", StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationException("fileName", "Only .3mf files on the printer's SD card can be deleted.");
        }

        var path = "/" + name;
        var attempted = false;
        bool found;
        try
        {
            found = await pool.RunAsync(async client =>
            {
                var sd = card(client);

                // The pool runs this again on a new connection when a kept one was lost, perhaps after the file was
                // already deleted; a file missing then is one this delete removed.
                if (!await sd.ExistsAsync(path, cancellationToken))
                {
                    return attempted;
                }

                attempted = true;
                await sd.DeleteIfExistsAsync(path, cancellationToken);
                return true;
            }, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is not AppException)
        {
            logger.LogWarning(ex, "Failed to delete '{FileName}' from the printer's SD card", name);
            throw new StorageUnavailableException($"\"{name}\" could not be deleted. Check that the printer is on, then try again.");
        }

        if (!found)
        {
            throw new NotFoundException($"\"{name}\" is not on the printer's SD card.");
        }
    }

    // The card's file system does not tell names apart that differ only in case.
    private static (string Name, long Size)? Named(IReadOnlyList<(string Name, long Size)> files, string name)
    {
        (string Name, long Size)? found = null;
        foreach (var file in files.Where(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            if (string.Equals(file.Name, name, StringComparison.Ordinal))
            {
                return file;
            }

            found ??= file;
        }

        return found;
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

    // Not every card's file system renames over a file. The old file is moved aside, never deleted, until the new one
    // has its name: when that fails, the old one is put back.
    private static async Task ReplaceAsync(IBambuCard sd, string part, string target, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            await sd.RenameAsync(part, target, cancellationToken);
            return;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (!await sd.ExistsAsync(target, cancellationToken))
            {
                throw;
            }
        }

        var aside = $"/octagrid-{Guid.NewGuid():N}.old";
        await sd.RenameAsync(target, aside, cancellationToken);
        try
        {
            await sd.RenameAsync(part, target, cancellationToken);
        }
        catch
        {
            await PutBackQuietlyAsync(sd, aside, target, logger);
            throw;
        }

        await CleanUpQuietlyAsync(timeout => sd.DeleteIfExistsAsync(aside, timeout), aside, logger);
    }

    private static Task PutBackQuietlyAsync(IBambuCard sd, string aside, string target, ILogger logger) =>
        CleanUpQuietlyAsync(
            async timeout =>
            {
                // A file at the target means the new one got its name after all: it stays, and so does the old one.
                if (!await sd.ExistsAsync(target, timeout))
                {
                    await sd.RenameAsync(aside, target, timeout);
                }
            },
            aside,
            logger);

    private static async Task CleanUpQuietlyAsync(Func<CancellationToken, Task> action, string path, ILogger logger)
    {
        // Its own time limit: the upload's token may be what ended it.
        using var timeout = new CancellationTokenSource(CleanUpTimeout);
        try
        {
            await action(timeout.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not finish handling '{Path}' on the printer's SD card; it may be left there", path);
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
