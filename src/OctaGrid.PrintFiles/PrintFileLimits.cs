namespace OctaGrid.PrintFiles;

/// <summary>
/// How much is read from a print file. A file's declared sizes are not trusted: a small archive can unpack to far
/// more than it claims.
/// </summary>
public static class PrintFileLimits
{
    /// <summary>The most entries an archive may hold.</summary>
    public const int MaxEntries = 10_000;

    /// <summary>
    /// The most bytes an archive's directory may take. It is loaded whole before its entries can be counted.
    /// </summary>
    public const int MaxDirectoryBytes = 8 * 1024 * 1024;

    /// <summary>The most bytes read from an entry that describes the print (XML or JSON).</summary>
    public const int MaxMetadataBytes = 16 * 1024 * 1024;

    /// <summary>The most bytes read from a picture.</summary>
    public const int MaxThumbnailBytes = 10 * 1024 * 1024;

    /// <summary>The most bytes read from all the pictures of one file together.</summary>
    public const int MaxPicturesBytes = 32 * 1024 * 1024;

    /// <summary>The most bytes fetched of a file that has to be read whole.</summary>
    public const long MaxFileBytes = 1024L * 1024 * 1024;

    /// <summary>
    /// How deep the elements of an XML entry may be nested. Slicers nest a few levels; building a document takes time
    /// that grows with the square of the depth.
    /// </summary>
    public const int MaxXmlDepth = 64;

    /// <summary>The most bytes read from the start of a G-code file, where its pictures are.</summary>
    public const int MaxGcodeHeadBytes = 2 * 1024 * 1024;

    /// <summary>The most bytes read from the end of a G-code file, where its totals and settings are.</summary>
    public const int MaxGcodeTailBytes = 1024 * 1024;
}
