using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using OctaGrid.Extensions.Models;

namespace OctaGrid.PrintFiles;

/// <summary>What a 3MF holds, as far as OctaGrid reads it.</summary>
/// <param name="Summary">The totals the slicer recorded; values it did not record are null.</param>
/// <param name="Plates">The sliced plates the file lists.</param>
/// <param name="Thumbnail">The file's picture; null when it has none.</param>
/// <param name="HasPlateGcode">Whether the file is sliced, and so can be printed.</param>
public sealed record ThreeMfContent(SliceSummary Summary, IReadOnlyList<BambuPlate> Plates, byte[]? Thumbnail, bool HasPlateGcode);

public static class ThreeMfExtractor
{
    private const string ThumbnailRelType = "http://schemas.openxmlformats.org/package/2006/relationships/metadata/thumbnail";
    private static readonly XNamespace RelsNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>The entry that holds the project's title.</summary>
    public const string ModelEntryName = "3D/3dmodel.model";

    /// <summary>The project title in the model entry's content; null when it has none or is not valid XML.</summary>
    public static string? ReadTitle(byte[] model) =>
        SafeXml.Load(model)?.Root?.Elements()
            .FirstOrDefault(e => e.Name.LocalName == "metadata" && (string?)e.Attribute("name") == "Title")?.Value;

    /// <summary>
    /// Reads a 3MF/gcode.3mf stream and extracts print metadata and the thumbnail bytes. Details that cannot be read
    /// are null.
    /// </summary>
    /// <exception cref="InvalidDataException">The stream is not a ZIP archive, or its directory is over a limit.</exception>
    public static (PrintMetadata Metadata, byte[]? Thumbnail) ExtractFromStream(Stream stream, string fileName, long? fileSize = null, bool leaveOpen = false)
    {
        var resolvedFileSize = fileSize ?? (stream.CanSeek ? stream.Length : 0);
        var content = Read(stream, leaveOpen);
        var summary = content.Summary;

        var metadata = new PrintMetadata(
            FileName: fileName,
            FileSize: resolvedFileSize,
            MaterialType: summary.MaterialType,
            NozzleDiameter: summary.NozzleDiameter,
            EstimatedTimeSeconds: summary.EstimatedTimeSeconds,
            FilamentWeightGrams: summary.FilamentWeightGrams
        );

        return (metadata, content.Thumbnail);
    }

    /// <summary>Everything read from a 3MF: its totals, plates and thumbnail, and whether it is sliced.</summary>
    /// <exception cref="InvalidDataException">The stream is not a ZIP archive, or its directory is over a limit.</exception>
    public static ThreeMfContent Read(Stream stream, bool leaveOpen = false)
    {
        using var archive = PrintFileArchive.Open(stream, leaveOpen);

        var sliceInfo = ReadMetadataEntry(archive, BambuSliceInfo.EntryName);
        var summary = sliceInfo is null ? new SliceSummary() : BambuSliceInfo.ReadSummary(sliceInfo);
        if (summary.NozzleDiameter is null || summary.MaterialType is null)
        {
            var (material, nozzle) = ExtractJsonFallback(archive);
            summary = summary with
            {
                MaterialType = summary.MaterialType ?? material,
                NozzleDiameter = summary.NozzleDiameter ?? nozzle,
            };
        }

        return new ThreeMfContent(
            summary,
            sliceInfo is null ? [] : BambuSliceInfo.ReadPlates(sliceInfo),
            ExtractThumbnail(archive),
            archive.Entries.Any(e => IsPlateGcode(e.FullName)));
    }

    // A sliced file holds Metadata/plate_<n>.gcode, which is what a print starts.
    private static bool IsPlateGcode(string entryName)
    {
        const string prefix = "Metadata/plate_";
        const string extension = ".gcode";

        return entryName.Length > prefix.Length + extension.Length
            && entryName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && entryName.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            && !entryName.AsSpan(prefix.Length, entryName.Length - prefix.Length - extension.Length).ContainsAnyExceptInRange('0', '9');
    }

    private static double? ExtractDoubleFromJsonElement(JsonElement elem) => elem.ValueKind switch
    {
        JsonValueKind.Number when elem.TryGetDouble(out var d) && double.IsFinite(d) => d,
        JsonValueKind.String when TryParseDouble(elem.GetString(), out var d) && double.IsFinite(d) => d,
        JsonValueKind.Array when elem.GetArrayLength() > 0 => ExtractDoubleFromJsonElement(elem[0]),
        _ => null
    };

    private static (string? Material, double? Nozzle) ExtractJsonFallback(ZipArchive archive)
    {
        // Check Metadata/plate_*.json first, then Metadata/project_settings.config (also JSON in Bambu/Orca)
        var jsonEntry = archive.Entries.FirstOrDefault(e =>
                e.FullName.StartsWith("Metadata/plate_", StringComparison.OrdinalIgnoreCase) &&
                e.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            ?? FindEntry(archive, "Metadata/project_settings.config");

        if (jsonEntry is null || ReadBounded(jsonEntry, PrintFileLimits.MaxMetadataBytes) is not { } content)
        {
            return (null, null);
        }

        try
        {
            // A byte array is parsed as it is, unlike a stream, so a byte order mark some tools write has to go first.
            using var jsonDoc = JsonDocument.Parse(content.AsMemory(content.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0));
            var root = jsonDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }

            double? nozzle = null;
            if (root.TryGetProperty("nozzle_diameter", out var nozzleElem))
            {
                nozzle = ExtractDoubleFromJsonElement(nozzleElem);
            }

            string? material = null;
            if (root.TryGetProperty("filament_type", out var matElem))
            {
                material = ExtractStringFromJsonElement(matElem);
            }

            return (material, nozzle);
        }
        // GetString throws InvalidOperationException for text that is not valid UTF-16, such as a lone surrogate.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return (null, null);
        }
    }

    private static string? ExtractStringFromJsonElement(JsonElement elem) => elem.ValueKind switch
    {
        JsonValueKind.String => elem.GetString(),
        JsonValueKind.Array => string.Join(", ", elem.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.String)
            .Select(e => e.GetString())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)),
        _ => null
    };

    private static byte[]? ExtractThumbnail(ZipArchive archive)
    {
        var thumbnailPath = TryGetThumbnailPathFromRels(archive)
                             ?? TryGetThumbnailPathFromModelSettings(archive);

        var thumbEntry = !string.IsNullOrEmpty(thumbnailPath)
            ? FindEntry(archive, thumbnailPath)
            : null;

        thumbEntry ??= FindEntry(archive, "Metadata/plate_1.png")
                    ?? FindEntry(archive, "Metadata/thumbnail.png")
                    ?? archive.Entries.FirstOrDefault(e =>
                        (e.FullName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                         e.FullName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)) &&
                        !e.FullName.Contains("_small", StringComparison.OrdinalIgnoreCase) && // Avoid tiny icons
                        (e.FullName.Contains("plate_1", StringComparison.OrdinalIgnoreCase) ||
                         e.FullName.Contains("thumbnail", StringComparison.OrdinalIgnoreCase) ||
                         e.FullName.Contains("cover", StringComparison.OrdinalIgnoreCase)));

        return thumbEntry is not null && ReadBounded(thumbEntry, PrintFileLimits.MaxThumbnailBytes) is { Length: > 0 } thumbnail
            ? thumbnail
            : null;
    }

    /// <summary>
    /// Fast path with GetEntry, falling back to case-insensitive and slash-normalized lookup.
    /// </summary>
    private static ZipArchiveEntry? FindEntry(ZipArchive archive, string path)
    {
        var normalized = path.Replace('\\', '/').TrimStart('/');
        return archive.GetEntry(normalized)
            ?? archive.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'), normalized, StringComparison.OrdinalIgnoreCase));
    }

    private static byte[]? ReadMetadataEntry(ZipArchive archive, string path) =>
        FindEntry(archive, path) is { } entry ? ReadBounded(entry, PrintFileLimits.MaxMetadataBytes) : null;

    // Counts what actually comes out instead of trusting the declared length. Null when over the limit or unreadable.
    private static byte[]? ReadBounded(ZipArchiveEntry entry, int maxBytes)
    {
        if (entry.Length > maxBytes)
        {
            return null;
        }

        try
        {
            using var content = entry.Open();
            using var result = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = content.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (result.Length + read > maxBytes)
                {
                    return null;
                }

                result.Write(buffer, 0, read);
            }

            return result.ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    private static string? TryGetThumbnailPathFromModelSettings(ZipArchive archive)
    {
        var doc = ReadMetadataEntry(archive, "Metadata/model_settings.config") is { } content ? SafeXml.Load(content) : null;
        return doc?.Descendants("metadata")
            .FirstOrDefault(m => (string?)m.Attribute("key") == "thumbnail_file")
            ?.Attribute("value")?.Value.TrimStart('/');
    }

    private static string? TryGetThumbnailPathFromRels(ZipArchive archive)
    {
        var doc = ReadMetadataEntry(archive, "_rels/.rels") is { } content ? SafeXml.Load(content) : null;
        return doc?.Descendants(RelsNs + "Relationship")
            .FirstOrDefault(r => (string?)r.Attribute("Type") == ThumbnailRelType)
            ?.Attribute("Target")?.Value.TrimStart('/');
    }

    private static bool TryParseDouble(string? value, out double result) =>
        double.TryParse(value?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
}
