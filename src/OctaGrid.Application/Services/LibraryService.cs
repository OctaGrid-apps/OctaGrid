using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Authorization;
using OctaGrid.Application.Library;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Validation;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Library;
using OctaGrid.Protocol.Permissions;
using FileLibrary = OctaGrid.Data.Models.Library;

namespace OctaGrid.Application.Services;

/// <summary>
/// A workspace's file library. Everything in it needs <see cref="Permission.ManageFiles"/>, reading included. Folder
/// changes go through the library, which keeps the rules about the whole tree; content is kept in the
/// <see cref="ILibraryFileStore"/>.
/// </summary>
public sealed class LibraryService
{
    private static readonly LibraryFileNameValidator FileNameValidator = new();
    private static readonly LibraryFolderNameValidator FolderNameValidator = new();

    private readonly WorkspaceAccess _access;
    private readonly OctaGridContext _context;
    private readonly ILibraryLimits _limits;
    private readonly ILogger<LibraryService> _logger;
    private readonly PrinterCommandsService _printers;
    private readonly PrintStartRecords _starts;
    private readonly ILibraryFileStore _store;

    public LibraryService(
        OctaGridContext context,
        WorkspaceAccess access,
        ILibraryFileStore store,
        ILibraryLimits limits,
        PrinterCommandsService printers,
        PrintStartRecords starts,
        ILogger<LibraryService>? logger = null)
    {
        _starts = starts;
        _context = context;
        _access = access;
        _store = store;
        _limits = limits;
        _printers = printers;
        _logger = logger ?? NullLogger<LibraryService>.Instance;
    }

    /// <summary>Every folder and file of the workspace's library, which is created when it is first asked for.</summary>
    public async Task<LibraryResponse> GetLibrary(Guid userId, Guid workspaceId, CancellationToken cancellationToken)
    {
        await _access.Require(userId, workspaceId, Permission.ManageFiles, cancellationToken);

        var library = await FindOrCreate(workspaceId, cancellationToken);
        var files = await _context.LibraryFiles
            .AsNoTracking()
            .Where(f => f.WorkspaceId == workspaceId)
            .ToListAsync(cancellationToken);

        // Sorted in memory so the order is the same for every database provider.
        return new LibraryResponse(
            library.Root.Id,
            library.Folders.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Select(ToResponse).ToList(),
            files.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Select(ToResponse).ToList(),
            files.Sum(f => f.SizeBytes));
    }

    /// <summary>Adds a file. A name already in use in the folder gets a number.</summary>
    /// <exception cref="ValidationException">The name or content is not accepted, or a limit is exceeded.</exception>
    /// <exception cref="StorageUnavailableException">The content could not be stored.</exception>
    public async Task<LibraryFileResponse> AddFile(Guid userId, Guid folderId, Stream content, string fileName, CancellationToken cancellationToken)
    {
        var workspaceId = await RequireForFolder(userId, folderId, cancellationToken);
        var name = ValidFileName(fileName);
        var limits = await _limits.ForWorkspaceAsync(workspaceId, cancellationToken);

        await using var staged = await _store.StageAsync(content, limits.MaxFileBytes, cancellationToken);
        if (limits.MaxTotalBytes is { } total)
        {
            var used = await _context.LibraryFiles.Where(f => f.WorkspaceId == workspaceId).SumAsync(f => f.SizeBytes, cancellationToken);
            if (used + staged.SizeBytes > total)
            {
                throw new ValidationException("file", "The library has no room for this file.");
            }
        }

        InspectedFile inspected;
        await using (var received = staged.OpenRead())
        {
            inspected = await LibraryFileInspector.InspectAsync(received, name, cancellationToken);
        }

        var id = Guid.CreateVersion7();
        var contentKey = new LibraryFileKey(workspaceId, id);
        var thumbnailKey = new LibraryFileKey(workspaceId, id, LibraryItem.Thumbnail);
        var saved = false;
        try
        {
            await _store.CommitAsync(staged, contentKey, cancellationToken);
            if (inspected.Thumbnail is { } thumbnail)
            {
                await using var picture = await _store.StageAsync(new MemoryStream(thumbnail), thumbnail.Length, cancellationToken);
                await _store.CommitAsync(picture, thumbnailKey, cancellationToken);
            }

            var file = LibraryFile.Create(
                id,
                workspaceId,
                folderId,
                userId,
                await FreeName(folderId, name, except: null, cancellationToken),
                inspected.Kind,
                staged.SizeBytes,
                staged.Sha256,
                inspected.Details,
                inspected.ThumbnailContentType);
            _context.LibraryFiles.Add(file);
            await Save(cancellationToken);
            saved = true;

            _logger.LogInformation("Added library file {FileId} ({SizeBytes} bytes, {Kind}) to workspace {WorkspaceId} by user {UserId}",
                file.Id, file.SizeBytes, file.Kind, workspaceId, userId);
            return ToResponse(file);
        }
        finally
        {
            if (!saved)
            {
                await DeleteQuietly(contentKey);
                await DeleteQuietly(thumbnailKey);
            }
        }
    }

    /// <exception cref="ConflictException">The file changed since <paramref name="version"/>.</exception>
    /// <exception cref="ValidationException">The name is not accepted, is taken, or changes the extension.</exception>
    public async Task<LibraryFileResponse> RenameFile(Guid userId, Guid fileId, string name, long version, CancellationToken cancellationToken)
    {
        var file = await LoadFile(userId, fileId, cancellationToken);
        EnsureCurrent(file, version);

        var newName = ValidFileName(name);
        var extension = LibraryNames.ExtensionOf(file.Name);
        if (!string.Equals(LibraryNames.ExtensionOf(newName), extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationException("name", $"The name must keep the extension '{extension}'.");
        }

        if (!string.Equals(await FreeName(file.FolderId, newName, file.Id, cancellationToken), newName, StringComparison.Ordinal))
        {
            throw new ValidationException("name", $"There is already a file named '{newName}' here.");
        }

        file.Rename(newName);
        await Save(cancellationToken);
        _logger.LogInformation("Renamed library file {FileId} by user {UserId}", file.Id, userId);
        return ToResponse(file);
    }

    /// <summary>Moves a file to another folder of the same library, numbering its name when it is taken there.</summary>
    /// <exception cref="ConflictException">The file changed since <paramref name="version"/>.</exception>
    /// <exception cref="NotFoundException">The folder is not in the file's library.</exception>
    public async Task<LibraryFileResponse> MoveFile(Guid userId, Guid fileId, Guid folderId, long version, CancellationToken cancellationToken)
    {
        var file = await LoadFile(userId, fileId, cancellationToken);
        EnsureCurrent(file, version);

        if (await WorkspaceOfFolder(folderId, cancellationToken) != file.WorkspaceId)
        {
            throw new NotFoundException(nameof(LibraryFolder), folderId);
        }

        if (folderId != file.FolderId)
        {
            file.Place(folderId, await FreeName(folderId, file.Name, file.Id, cancellationToken));
            await Save(cancellationToken);
            _logger.LogInformation("Moved library file {FileId} to folder {FolderId} by user {UserId}", file.Id, folderId, userId);
        }

        return ToResponse(file);
    }

    public async Task DeleteFile(Guid userId, Guid fileId, CancellationToken cancellationToken)
    {
        var file = await LoadFile(userId, fileId, cancellationToken);
        Remove(file);
        await Save(cancellationToken);
        _logger.LogInformation("Deleted library file {FileId} by user {UserId}", file.Id, userId);
    }

    /// <summary>
    /// Copies a file to a printer of the same workspace under its own name. It never starts a print.
    /// </summary>
    /// <returns>The name the file has on the printer.</returns>
    /// <exception cref="ValidationException">
    /// The printer belongs to another workspace, has no agent, or its connector does not accept this kind of file.
    /// </exception>
    /// <exception cref="NotFoundException">There is no such file or printer.</exception>
    /// <exception cref="FileExistsException">The printer has a file of this name and <paramref name="overwrite"/> is false.</exception>
    /// <exception cref="AgentUnavailableException">The printer's agent cannot be reached.</exception>
    public async Task<string> Send(Guid userId, Guid fileId, Guid printerId, bool overwrite, CancellationToken cancellationToken)
    {
        var file = await LoadFile(userId, fileId, cancellationToken);
        var printer = await _context.Printers
            .AsNoTracking()
            .Where(p => p.Id == printerId)
            .Select(p => new { p.WorkspaceId, p.ConnectorId, p.AgentId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException(nameof(Printer), printerId);
        await _access.Require(userId, printer.WorkspaceId, Permission.ManageFiles, cancellationToken);
        if (printer.WorkspaceId != file.WorkspaceId)
        {
            throw new ValidationException("printerId", "The printer belongs to another workspace than the file.");
        }

        var agentId = printer.AgentId ?? throw new ValidationException("printerId", "The printer has no agent to connect to it.");
        var connector = (await _printers.GetConnectors(userId, agentId, cancellationToken))
            .FirstOrDefault(c => string.Equals(c.Id, printer.ConnectorId, StringComparison.OrdinalIgnoreCase));
        if (connector?.AcceptsUpload(file.Name) != true)
        {
            throw new ValidationException("printerId", $"This printer cannot receive {file.Name}.");
        }

        await using var content = await _store.OpenReadAsync(new LibraryFileKey(file.WorkspaceId, file.Id), cancellationToken);
        await _printers.UploadFile(userId, printerId, content, file.Name, overwrite, cancellationToken);
        var storedSize = await StoredSizeAsync(agentId, printerId, file.Name, cancellationToken);
        await _starts.RecordCopyAsync(file.Id, printerId, file.Name, storedSize);
        _logger.LogInformation("Sent library file {FileId} to printer {PrinterId} by user {UserId}", file.Id, printerId, userId);
        return file.Name;
    }

    // What a later job's file details are compared with: a printer may rewrite a file it receives, so the library
    // file's size would not match. The file is on the printer already, so a check that fails or is cancelled only
    // leaves the size unknown.
    private async Task<long?> StoredSizeAsync(Guid agentId, Guid printerId, string fileName, CancellationToken cancellationToken)
    {
        try
        {
            return (await _printers.FindFileAsync(agentId, printerId, fileName, cancellationToken))?.FileSize;
        }
        catch (Exception ex) when (ex is AppException or OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not read the size of the file on printer {PrinterId} after a library send", printerId);
            return null;
        }
    }

    /// <summary>The file's content. The caller disposes the stream.</summary>
    public async Task<Stream> OpenFile(Guid userId, Guid fileId, CancellationToken cancellationToken)
    {
        var file = await LoadFile(userId, fileId, cancellationToken);
        return await _store.OpenReadAsync(new LibraryFileKey(file.WorkspaceId, file.Id), cancellationToken);
    }

    /// <returns>Null when the file has no thumbnail.</returns>
    public async Task<PrintThumbnail?> GetThumbnail(Guid userId, Guid fileId, CancellationToken cancellationToken)
    {
        var file = await LoadFile(userId, fileId, cancellationToken);
        if (file.ThumbnailContentType is not { } contentType)
        {
            return null;
        }

        await using var content = await _store.OpenReadAsync(new LibraryFileKey(file.WorkspaceId, file.Id, LibraryItem.Thumbnail), cancellationToken);
        using var data = new MemoryStream();
        await content.CopyToAsync(data, cancellationToken);
        return new PrintThumbnail(contentType, data.ToArray());
    }

    public async Task<LibraryFolderResponse> CreateFolder(Guid userId, Guid parentFolderId, string name, CancellationToken cancellationToken)
    {
        var library = await LoadLibraryOf(userId, parentFolderId, cancellationToken);
        var folder = library.AddFolder(parentFolderId, ValidFolderName(name));

        // The id is set by the factory, so EF has to be told the folder is new.
        _context.LibraryFolders.Add(folder);
        await Save(cancellationToken);
        _logger.LogInformation("Created library folder {FolderId} in workspace {WorkspaceId} by user {UserId}", folder.Id, library.WorkspaceId, userId);
        return ToResponse(folder);
    }

    public async Task RenameFolder(Guid userId, Guid folderId, string name, CancellationToken cancellationToken)
    {
        var library = await LoadLibraryOf(userId, folderId, cancellationToken);
        library.RenameFolder(folderId, ValidFolderName(name));
        await Save(cancellationToken);
        _logger.LogInformation("Renamed library folder {FolderId} by user {UserId}", folderId, userId);
    }

    /// <exception cref="NotFoundException">The destination is not in the folder's library.</exception>
    public async Task MoveFolder(Guid userId, Guid folderId, Guid parentFolderId, CancellationToken cancellationToken)
    {
        var library = await LoadLibraryOf(userId, folderId, cancellationToken);
        library.MoveFolder(folderId, parentFolderId);
        await Save(cancellationToken);
        _logger.LogInformation("Moved library folder {FolderId} into {ParentFolderId} by user {UserId}", folderId, parentFolderId, userId);
    }

    /// <summary>Deletes a folder with every folder and file in it, in one save.</summary>
    public async Task DeleteFolder(Guid userId, Guid folderId, CancellationToken cancellationToken)
    {
        var library = await LoadLibraryOf(userId, folderId, cancellationToken);
        var removed = library.RemoveFolder(folderId);
        var removedIds = removed.Select(f => f.Id).ToList();
        var files = await _context.LibraryFiles.Where(f => removedIds.Contains(f.FolderId)).ToListAsync(cancellationToken);

        foreach (var file in files)
        {
            Remove(file);
        }

        _context.LibraryFolders.RemoveRange(removed);
        await Save(cancellationToken);
        _logger.LogInformation("Deleted library folder {FolderId} with {FolderCount} folders and {FileCount} files by user {UserId}",
            folderId, removed.Count, files.Count, userId);
    }

    private void Remove(LibraryFile file)
    {
        file.MarkRemoved();
        _context.LibraryFiles.Remove(file);
    }

    private async Task<FileLibrary> FindOrCreate(Guid workspaceId, CancellationToken cancellationToken)
    {
        if (await Find(workspaceId, cancellationToken) is { } existing)
        {
            return existing;
        }

        var library = FileLibrary.Create(workspaceId);
        _context.Libraries.Add(library);
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
            return library;
        }
        catch (DbUpdateException)
        {
            // Another call created it first: one library per workspace is a unique index.
            _context.ChangeTracker.Clear();
            return await Find(workspaceId, cancellationToken) ?? throw new NotFoundException(nameof(Workspace), workspaceId);
        }
    }

    private Task<FileLibrary?> Find(Guid workspaceId, CancellationToken cancellationToken) =>
        _context.Libraries.Include(l => l.Folders).FirstOrDefaultAsync(l => l.WorkspaceId == workspaceId, cancellationToken);

    private async Task<Guid> WorkspaceOfFolder(Guid folderId, CancellationToken cancellationToken) =>
        await _context.LibraryFolders
            .AsNoTracking()
            .Where(f => f.Id == folderId)
            .Join(_context.Libraries, f => f.LibraryId, l => l.Id, (_, library) => (Guid?)library.WorkspaceId)
            .FirstOrDefaultAsync(cancellationToken)
        ?? throw new NotFoundException(nameof(LibraryFolder), folderId);

    // Also the authorization: it fails unless the user may manage the files of the folder's workspace.
    private async Task<Guid> RequireForFolder(Guid userId, Guid folderId, CancellationToken cancellationToken)
    {
        var workspaceId = await WorkspaceOfFolder(folderId, cancellationToken);
        await _access.Require(userId, workspaceId, Permission.ManageFiles, cancellationToken);
        return workspaceId;
    }

    private async Task<FileLibrary> LoadLibraryOf(Guid userId, Guid folderId, CancellationToken cancellationToken)
    {
        var workspaceId = await RequireForFolder(userId, folderId, cancellationToken);
        return await Find(workspaceId, cancellationToken) ?? throw new NotFoundException(nameof(LibraryFolder), folderId);
    }

    // Also the authorization, as above.
    private async Task<LibraryFile> LoadFile(Guid userId, Guid fileId, CancellationToken cancellationToken)
    {
        var file = await _context.LibraryFiles.FirstOrDefaultAsync(f => f.Id == fileId, cancellationToken)
            ?? throw new NotFoundException(nameof(LibraryFile), fileId);
        await _access.Require(userId, file.WorkspaceId, Permission.ManageFiles, cancellationToken);
        return file;
    }

    // The name without surrounding spaces. One message is reported, as the UI shows the exception's message.
    private static string ValidFileName(string name) => Checked(FileNameValidator.Validate(name), name);

    private static string ValidFolderName(string name) => Checked(FolderNameValidator.Validate(name), name);

    private static string Checked(FluentValidation.Results.ValidationResult result, string name) =>
        result.IsValid ? name.Trim() : throw new ValidationException("name", result.Errors[0].ErrorMessage);

    private async Task<string> FreeName(Guid folderId, string name, Guid? except, CancellationToken cancellationToken)
    {
        var taken = await _context.LibraryFiles
            .AsNoTracking()
            .Where(f => f.FolderId == folderId && f.Id != except)
            .Select(f => f.NormalizedName)
            .ToListAsync(cancellationToken);
        return LibraryNames.Free(name, taken.ToHashSet(StringComparer.Ordinal), LibraryFile.Normalize);
    }

    // The database refuses what changed meanwhile: a name just taken, or a folder just deleted.
    private async Task Save(CancellationToken cancellationToken)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            throw new ConflictException(ex);
        }
    }

    private async Task DeleteQuietly(LibraryFileKey key)
    {
        try
        {
            await _store.DeleteAsync(key, CancellationToken.None);
        }
        catch (StorageUnavailableException ex)
        {
            // The failure that brought us here is the one to report; the content stays behind unused.
            _logger.LogWarning(ex, "Could not delete the content of library file {FileId} that was not saved", key.FileId);
        }
    }

    private static void EnsureCurrent(LibraryFile file, long version)
    {
        if (file.Version != version)
        {
            throw new ConflictException();
        }
    }

    private static LibraryFolderResponse ToResponse(LibraryFolder folder) => new(folder.Id, folder.ParentId, folder.Name);

    private static LibraryFileResponse ToResponse(LibraryFile file) =>
        new(file.Id, file.FolderId, file.Name, ToFormat(file.Kind), file.SizeBytes, file.CreatedAt, file.Version)
        {
            MaterialType = file.MaterialType,
            NozzleDiameter = file.NozzleDiameter,
            EstimatedTimeSeconds = file.EstimatedTimeSeconds,
            FilamentWeightGrams = file.FilamentWeightGrams,
            Plates = file.Plates,
            HasThumbnail = file.ThumbnailContentType is not null,
        };

    private static LibraryFileFormat ToFormat(LibraryFileKind kind) => kind switch
    {
        LibraryFileKind.Gcode => LibraryFileFormat.Gcode,
        LibraryFileKind.SlicedThreeMf => LibraryFileFormat.SlicedThreeMf,
        LibraryFileKind.ProjectThreeMf => LibraryFileFormat.ProjectThreeMf,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "A stored library file kind has no wire format."),
    };
}
