namespace OctaGrid.Application.Library;

/// <summary>
/// What the names of library files and folders are made of. Whether a name is acceptable is decided by
/// <see cref="Validation.LibraryFileNameValidator"/> and <see cref="Validation.LibraryFolderNameValidator"/>.
/// </summary>
internal static class LibraryNames
{
    public const int MaxFileLength = 200;
    public const int MaxFolderLength = 100;

    // Longest first: "a.gcode.3mf" has the extension ".gcode.3mf", not ".3mf".
    private static readonly string[] Extensions = [".gcode.3mf", ".gcode", ".3mf"];

    /// <summary>The extension as the name writes it, or empty when it is not one the library keeps.</summary>
    public static string ExtensionOf(string name) =>
        Extensions.FirstOrDefault(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) is { } found
            ? name[^found.Length..]
            : string.Empty;

    /// <summary>The name, or when it is taken the first free "name (n)", cut to fit.</summary>
    /// <param name="name">A name that passed <see cref="Validation.LibraryFileNameValidator"/>.</param>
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
}
