using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.Library;

/// <summary>The rules for the names of library files and folders.</summary>
internal static class LibraryNames
{
    public const int MaxFileLength = 200;
    public const int MaxFolderLength = 100;

    // Longest first: "a.gcode.3mf" has the extension ".gcode.3mf", not ".3mf".
    private static readonly string[] Extensions = [".gcode.3mf", ".gcode", ".3mf"];

    /// <summary>The name without surrounding spaces.</summary>
    /// <exception cref="ValidationException">It is not a name a library file may have.</exception>
    public static string File(string? name)
    {
        var trimmed = Check(name, MaxFileLength);
        var extension = ExtensionOf(trimmed);
        if (extension.Length == 0)
        {
            throw new ValidationException("name", "Only .gcode and .3mf files can be kept in the library.");
        }

        return extension.Length == trimmed.Length
            ? throw new ValidationException("name", "The file needs a name before its extension.")
            : trimmed;
    }

    /// <exception cref="ValidationException">It is not a name a folder may have.</exception>
    public static string Folder(string? name) => Check(name, MaxFolderLength);

    /// <summary>The extension as the name writes it, or empty when it is not one the library keeps.</summary>
    public static string ExtensionOf(string name) =>
        Extensions.FirstOrDefault(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) is { } found
            ? name[^found.Length..]
            : string.Empty;

    /// <summary>The name, or when it is taken the first free "name (n)", cut to fit.</summary>
    /// <param name="name">A name that passed <see cref="File"/>.</param>
    /// <param name="taken">The names in use, normalized.</param>
    /// <param name="normalize">How names are compared.</param>
    public static string Free(string name, IReadOnlySet<string> taken, Func<string, string> normalize)
    {
        if (!taken.Contains(normalize(name)))
        {
            return name;
        }

        var extension = ExtensionOf(name);
        var stem = name[..^extension.Length];
        for (var number = 2; ; number++)
        {
            var suffix = $" ({number}){extension}";
            var candidate = stem[..Math.Min(stem.Length, MaxFileLength - suffix.Length)] + suffix;
            if (!taken.Contains(normalize(candidate)))
            {
                return candidate;
            }
        }
    }

    private static string Check(string? name, int maxLength)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || trimmed is "." or "..")
        {
            throw new ValidationException("name", "Enter a name.");
        }

        if (trimmed.Length > maxLength)
        {
            throw new ValidationException("name", $"The name may be at most {maxLength} characters long.");
        }

        return trimmed.IndexOfAny(['/', '\\']) >= 0 || trimmed.Any(char.IsControl)
            ? throw new ValidationException("name", "The name cannot contain slashes or control characters.")
            : trimmed;
    }
}
