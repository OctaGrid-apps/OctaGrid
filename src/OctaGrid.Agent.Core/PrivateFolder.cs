using System.Runtime.Versioning;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Agent.Core;

/// <summary>Folders and files that only the current user may open or change.</summary>
/// <remarks>
/// Whoever can change a parent folder can replace the folder itself, whatever its own permissions are. So the parents
/// must already be under the current user's control, as those of <see cref="AgentLocalData.Temporary"/> are.
/// On Windows a folder inherits its access rules, which makes the parent decide those as well.
/// </remarks>
internal static class PrivateFolder
{
    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerOnlyFolder = OwnerOnlyFile | UnixFileMode.UserExecute;

    private static readonly TimeSpan LeftoverAge = TimeSpan.FromDays(1);

    /// <summary>Creates the folder, or takes over an existing one after closing it to other accounts.</summary>
    /// <exception cref="IOException">The folder is a link, belongs to another account or cannot be created.</exception>
    public static void Create(string path)
    {
        // With a separator or a dot at the end, Unix looks at what a link leads to instead of at the link.
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (new DirectoryInfo(path).LinkTarget is not null)
        {
            throw new IOException($"The folder '{path}' is a link to another place, so OctaGrid does not use it. Delete the link and try again.");
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }

        try
        {
            CreateOwnerOnly(path);

            // Only the owner (or root) may change the mode, so this also refuses a folder of another account.
            File.SetUnixFileMode(path, OwnerOnlyFolder);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException($"The folder '{path}' cannot be made private to the current user, so OctaGrid does not use it. It may belong to another account.", ex);
        }
    }

    // CreateDirectory gives its mode only to the last folder. A parent it creates gets the default one, which can let
    // other accounts replace what is in it.
    [UnsupportedOSPlatform("windows")]
    private static void CreateOwnerOnly(string path)
    {
        if (Directory.Exists(path))
        {
            return;
        }

        if (Path.GetDirectoryName(path) is { Length: > 0 } parent)
        {
            CreateOwnerOnly(parent);
        }

        Directory.CreateDirectory(path, OwnerOnlyFolder);
    }

    /// <summary><see cref="Create"/> for a user's request, which reports only an <see cref="AppException"/> with its reason.</summary>
    /// <param name="path">The folder.</param>
    /// <param name="field">What the request was about, for the error.</param>
    /// <exception cref="ValidationException">The folder cannot be used.</exception>
    public static void CreateForRequest(string path, string field)
    {
        try
        {
            Create(path);
        }
        catch (IOException ex)
        {
            throw new ValidationException(field, ex.Message);
        }
    }

    /// <summary>Creates a file in a private folder. Fails when the file exists.</summary>
    public static FileStream CreateFile(string path, FileAccess access, FileOptions options)
    {
        var settings = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = access,
            Share = FileShare.None,
            BufferSize = 81920,
            Options = options,
        };
        if (!OperatingSystem.IsWindows())
        {
            settings.UnixCreateMode = OwnerOnlyFile;
        }

        return new FileStream(path, settings);
    }

    /// <summary>
    /// Deletes files an agent that crashed left behind: those named by an id, with one of the given extensions, that
    /// nobody wrote to for a day. Files that are in use or have another name are left alone.
    /// </summary>
    public static void DeleteLeftovers(string path, TimeProvider time, params ReadOnlySpan<string> extensions)
    {
        var cutoff = (time.GetUtcNow() - LeftoverAge).UtcDateTime;
        foreach (var file in Directory.EnumerateFiles(path))
        {
            if (!extensions.Contains(Path.GetExtension(file))
                || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)
                || File.GetLastWriteTimeUtc(file) > cutoff)
            {
                continue;
            }

            try
            {
                // Unix deletes a file that is in use, so ask for it exclusively first: that fails while an agent has it open.
                new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 0, FileOptions.DeleteOnClose).Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use, or already deleted by another agent. The next start of an upload or download tries again.
            }
        }
    }
}
