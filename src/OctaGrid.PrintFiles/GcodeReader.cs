using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OctaGrid.PrintFiles;

/// <summary>What a G-code file's slicer comments hold.</summary>
/// <param name="Summary">The values the slicer recorded; values it did not record are null.</param>
/// <param name="Thumbnail">The largest PNG or JPEG picture embedded in the file; null when it has none.</param>
public sealed record GcodeContent(SliceSummary Summary, byte[]? Thumbnail);

/// <summary>
/// Reads the comments OrcaSlicer writes into G-code: pictures at the start, totals and settings at the end. Only those
/// two ends are read, whatever the size of the file.
/// </summary>
public static partial class GcodeReader
{
    /// <summary>Reads the details of a G-code file. Details that cannot be read are null.</summary>
    /// <param name="stream">The file; it must be seekable and stays open.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    public static async Task<GcodeContent> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var head = await ReadAsync(stream, 0, PrintFileLimits.MaxGcodeHeadBytes, cancellationToken);
        var tailStart = Math.Max(0, stream.Length - PrintFileLimits.MaxGcodeTailBytes);
        var tail = await ReadAsync(stream, tailStart, PrintFileLimits.MaxGcodeTailBytes, cancellationToken);

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        AddValues(values, tail);

        return new GcodeContent(
            new SliceSummary(
                Materials(values.GetValueOrDefault("filament_type")),
                Number(values.GetValueOrDefault("nozzle_diameter")?.Split(',')[0]),
                Seconds(values.GetValueOrDefault("estimated printing time (normal mode)")),
                Number(values.GetValueOrDefault("total filament used [g]") ?? values.GetValueOrDefault("filament used [g]"))),
            LargestThumbnail(head));
    }

    private static async Task<string> ReadAsync(Stream stream, long start, int maxBytes, CancellationToken cancellationToken)
    {
        stream.Position = start;
        var buffer = new byte[(int)Math.Min(maxBytes, stream.Length - start)];
        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    // "; key = value"; a later line replaces an earlier one.
    private static void AddValues(Dictionary<string, string> values, string text)
    {
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            // The key starts at 2: a banner such as "; = = =" has its first " = " before that.
            if (!line.StartsWith("; ") || line.IndexOf(" = ") is var separator && separator < 2)
            {
                continue;
            }

            values[line[2..separator].ToString()] = line[(separator + 3)..].Trim().ToString();
        }
    }

    private static string? Materials(string? value)
    {
        var materials = value?.Split(';', StringSplitOptions.TrimEntries)
            .Select(m => m.Trim('"'))
            .Where(m => m.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return materials is { Count: > 0 } ? string.Join(", ", materials) : null;
    }

    private static double? Number(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
        && double.IsFinite(number)
        && number > 0
            ? number
            : null;

    // "1d 2h 3m 4s", each part optional.
    private static double? Seconds(string? value)
    {
        if (value is null || Duration().Match(value) is not { Success: true } match)
        {
            return null;
        }

        int Part(string name) => match.Groups[name] is { Success: true } part ? int.Parse(part.Value, CultureInfo.InvariantCulture) : 0;

        var seconds = (Part("d") * 86400) + (Part("h") * 3600) + (Part("m") * 60) + Part("s");
        return seconds > 0 ? seconds : null;
    }

    private static byte[]? LargestThumbnail(string head)
    {
        string? largest = null;
        var largestArea = 0L;
        var area = 0L;
        StringBuilder? block = null;

        foreach (var line in head.AsSpan().EnumerateLines())
        {
            if (ThumbnailBegin().Match(line.ToString()) is { Success: true } begin)
            {
                area = long.Parse(begin.Groups["width"].Value, CultureInfo.InvariantCulture)
                    * long.Parse(begin.Groups["height"].Value, CultureInfo.InvariantCulture);
                block = new StringBuilder();
            }
            else if (block is not null && line.StartsWith("; thumbnail") && line.TrimEnd().EndsWith(" end"))
            {
                if (area > largestArea)
                {
                    largest = block.ToString();
                    largestArea = area;
                }

                block = null;
            }
            else
            {
                block?.Append(line.TrimStart(';').Trim());
            }
        }

        if (largest is null)
        {
            return null;
        }

        var picture = new byte[largest.Length / 4 * 3];
        return Convert.TryFromBase64String(largest, picture, out var written) && written > 0 ? picture[..written] : null;
    }

    // [0-9], not \d, which also matches digits of other scripts that Parse refuses.
    [GeneratedRegex(@"^(?:(?<d>[0-9]{1,4})d ?)?(?:(?<h>[0-9]{1,2})h ?)?(?:(?<m>[0-9]{1,2})m ?)?(?:(?<s>[0-9]{1,2})s)?$")]
    private static partial Regex Duration();

    // QOI pictures ("thumbnail_QOI") are left out: nothing here can show them.
    [GeneratedRegex(@"^; thumbnail(?:_JPG)? begin (?<width>[0-9]{1,5})x(?<height>[0-9]{1,5}) \d+")]
    private static partial Regex ThumbnailBegin();
}
