namespace OctaGrid.PrintFiles;

/// <summary>
/// How much is read from a print file. A file's declared sizes are not trusted: a small archive can unpack to far
/// more than it claims.
/// </summary>
public static class PrintFileLimits
{
    /// <summary>The most entries an archive may hold.</summary>
    public const int MaxEntries = 10_000;

    /// <summary>The most bytes read from an entry that describes the print (XML or JSON).</summary>
    public const int MaxMetadataBytes = 16 * 1024 * 1024;

    /// <summary>The most bytes read from a picture.</summary>
    public const int MaxThumbnailBytes = 10 * 1024 * 1024;

    /// <summary>The most bytes read from the start of a G-code file, where its pictures are.</summary>
    public const int MaxGcodeHeadBytes = 2 * 1024 * 1024;

    /// <summary>The most bytes read from the end of a G-code file, where its totals and settings are.</summary>
    public const int MaxGcodeTailBytes = 1024 * 1024;
}
