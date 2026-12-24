using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Printers;

/// <summary>
/// What the name of a file on a printer may look like in a request. The backend checks a name before it sends it and the
/// agent checks it again before it reaches a connector, so a name can never point outside the printer's own storage.
/// </summary>
public static class PrinterFileNameRules
{
    /// <summary>The most characters a name may have, with the folders in front of it.</summary>
    public const int MaxLength = 1024;

    /// <summary>The most files one request may name.</summary>
    public const int MaxFiles = 50;

    /// <summary>
    /// Whether a name can be that of a file a printer has. It may have folders in front of it, also after a leading slash,
    /// because some printers name their files by path.
    /// </summary>
    /// <param name="fileName">The name to check; null and empty are not valid.</param>
    /// <returns>
    /// True when the name has at most <see cref="MaxLength"/> characters on one line, does not end in a folder and has no
    /// <c>.</c> or <c>..</c> in place of a folder or file.
    /// </returns>
    public static bool IsValid(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)
            || fileName.Length > MaxLength
            || fileName.Any(ConsoleCommandRules.IsLineBreakOrControl))
        {
            return false;
        }

        var parts = fileName.Split('/', '\\').Select(p => p.Trim()).ToList();
        return parts[^1].Length > 0 && !parts.Any(p => p is "." or "..");
    }

    /// <summary>Whether a file can be stored on a printer under a name: as <see cref="IsValid"/>, but without folders.</summary>
    /// <param name="fileName">The name to check; null and empty are not valid.</param>
    /// <returns>True when the name is valid and has no slash or backslash.</returns>
    public static bool IsValidForUpload(string? fileName) =>
        IsValid(fileName) && fileName!.AsSpan().IndexOfAny('/', '\\') < 0;
}
