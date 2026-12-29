using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using OctaGrid.Extensions.Models;

namespace OctaGrid.PrintFiles;

/// <summary>A filament a plate prints with.</summary>
/// <param name="Id">The filament's number in the project, from 1. The start command maps filaments by it.</param>
/// <param name="Type">The filament type, such as "PLA".</param>
/// <param name="Color">The colour as six upper-case hex digits (RRGGBB), or empty when the file has none.</param>
public sealed record BambuPlateFilament(int Id, string Type, string Color)
{
    /// <summary>
    /// The nozzle the filament is sliced for, as the printer numbers them: 0 is the right one, 1 the left. Null when
    /// the file was sliced for one nozzle, or its project settings were not read.
    /// </summary>
    public int? Nozzle { get; init; }
}

/// <summary>A sliced plate of a .gcode.3mf.</summary>
/// <param name="Index">The plate's number, from 1: its G-code is <c>Metadata/plate_&lt;Index&gt;.gcode</c>.</param>
/// <param name="Filaments">The filaments the plate uses.</param>
/// <param name="EstimatedTimeSeconds">The slicer's estimate of the print time.</param>
/// <param name="WeightGrams">The filament the plate uses, in grams.</param>
public sealed record BambuPlate(
    int Index,
    IReadOnlyList<BambuPlateFilament> Filaments,
    double? EstimatedTimeSeconds = null,
    double? WeightGrams = null)
{
    /// <summary>The code of the printer model the plate was sliced for, such as "O1D" for an H2D; null when the file does not say.</summary>
    public string? PrinterModelId { get; init; }
}

/// <summary>What a whole sliced file prints, over all its plates. A value is null when the file does not record it.</summary>
/// <param name="MaterialType">The filament types, for example "PLA, PETG".</param>
/// <param name="NozzleDiameter">The nozzle diameter in millimetres.</param>
/// <param name="EstimatedTimeSeconds">The slicer's estimate of the print time.</param>
/// <param name="FilamentWeightGrams">The filament used, in grams.</param>
public sealed record SliceSummary(
    string? MaterialType = null,
    double? NozzleDiameter = null,
    double? EstimatedTimeSeconds = null,
    double? FilamentWeightGrams = null);

/// <summary>Reads <c>Metadata/slice_info.config</c>, which lists only plates that have G-code.</summary>
public static class BambuSliceInfo
{
    /// <summary>The entry of a .gcode.3mf that describes its sliced plates.</summary>
    public const string EntryName = "Metadata/slice_info.config";

    /// <summary>The entry that holds the slicer's settings, as JSON. It says which extruder is which nozzle.</summary>
    public const string ProjectSettingsEntryName = "Metadata/project_settings.config";

    private const string PlatePicturePrefix = "Metadata/plate_";

    // Bambu Studio writes PNG; other slicers' 3MFs can carry JPEG, as the file list's thumbnails already allow.
    // In order of preference, for a plate that has more than one.
    private static readonly (string Extension, string ContentType)[] PlatePictureFormats =
    [
        (".png", "image/png"),
        (".jpg", "image/jpeg"),
        (".jpeg", "image/jpeg"),
    ];

    /// <summary>
    /// Whether an entry is a plate's picture (<c>Metadata/plate_&lt;n&gt;.png</c>, or .jpg/.jpeg), not one of the
    /// other pictures Bambu Studio writes per plate, such as <c>plate_1_small.png</c> or <c>plate_no_light_1.png</c>.
    /// </summary>
    public static bool IsPlatePicture(string entryName)
    {
        if (!entryName.StartsWith(PlatePicturePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var (extension, _) in PlatePictureFormats)
        {
            if (entryName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                var number = entryName.AsSpan(PlatePicturePrefix.Length, entryName.Length - PlatePicturePrefix.Length - extension.Length);
                return number.Length > 0 && !number.ContainsAnyExceptInRange('0', '9');
            }
        }

        return false;
    }

    /// <summary>The picture of <paramref name="plate"/> among entries read from its file, or null when it has none.</summary>
    /// <param name="entries">Entries keyed by name, case-insensitively, as the 3MF reader returns them.</param>
    public static PrintThumbnail? PlatePicture(BambuPlate plate, IReadOnlyDictionary<string, byte[]> entries)
    {
        foreach (var (extension, contentType) in PlatePictureFormats)
        {
            if (entries.TryGetValue($"{PlatePicturePrefix}{plate.Index}{extension}", out var data) && data.Length > 0)
            {
                return new PrintThumbnail(contentType, data);
            }
        }

        return null;
    }

    /// <summary>The sliced plates of the entry's content; none when it is not valid XML.</summary>
    public static IReadOnlyList<BambuPlate> ReadPlates(byte[] sliceInfo) =>
        ReadPlates(sliceInfo, null);

    /// <summary>The sliced plates of the entry's content, each filament with its nozzle; none when it is not valid XML.</summary>
    /// <param name="sliceInfo">The content of <see cref="EntryName"/>.</param>
    /// <param name="projectSettings">The content of <see cref="ProjectSettingsEntryName"/>, or null when it was not read.</param>
    public static IReadOnlyList<BambuPlate> ReadPlates(byte[] sliceInfo, byte[]? projectSettings) =>
        SafeXml.Load(sliceInfo) is { } document ? ReadPlates(document, ReadNozzlesOfExtruders(projectSettings)) : [];

    /// <summary>The totals of the entry's content; all null when it is not valid XML.</summary>
    public static SliceSummary ReadSummary(byte[] sliceInfo)
    {
        if (SafeXml.Load(sliceInfo) is not { } document)
        {
            return new SliceSummary();
        }

        var filaments = document.Descendants("filament").ToList();
        var materials = filaments
            .Select(f => ((string?)f.Attribute("type"))?.Trim())
            .Where(type => !string.IsNullOrEmpty(type))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Slicers record the nozzle on a filament, on a nozzle element, or as one list for the file.
        var nozzle = filaments.Select(f => (string?)f.Attribute("nozzle_diameter"))
                .FirstOrDefault(d => !string.IsNullOrWhiteSpace(d))
            ?? document.Descendants("nozzle").Select(n => (string?)n.Attribute("nozzle_diameter"))
                .FirstOrDefault(d => !string.IsNullOrWhiteSpace(d))
            ?? document.Descendants("metadata")
                .FirstOrDefault(m => (string?)m.Attribute("key") == "nozzle_diameters")
                ?.Attribute("value")?.Value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();

        return new SliceSummary(
            materials.Count > 0 ? string.Join(", ", materials) : null,
            Parse(nozzle),
            Sum(document.Descendants("metadata")
                .Where(m => (string?)m.Attribute("key") == "prediction")
                .Select(m => (string?)m.Attribute("value"))),
            Sum(filaments.Select(f => (string?)f.Attribute("used_g"))));
    }

    // The sliced plates in the order the file lists them. Plates without a valid index are skipped.
    private static List<BambuPlate> ReadPlates(XDocument sliceInfo, IReadOnlyList<int> nozzlesOfExtruders) =>
        sliceInfo.Descendants("plate")
            .Select(plate => (Index: ParseInt(Metadata(plate, "index")), Plate: plate))
            .Where(p => p.Index > 0)
            .Select(p => (p.Index, p.Plate, Extruders: ReadExtrudersOfFilaments(p.Plate)))
            .Select(p => new BambuPlate(
                p.Index,
                p.Plate.Elements("filament")
                    .Select(f => (Id: ParseInt((string?)f.Attribute("id")), Filament: f))
                    .Where(f => f.Id > 0)
                    .Select(f => new BambuPlateFilament(
                        f.Id,
                        ((string?)f.Filament.Attribute("type"))?.Trim() ?? string.Empty,
                        HexColor.Normalize((string?)f.Filament.Attribute("color")) ?? string.Empty)
                    {
                        Nozzle = NozzleOf(f.Id, p.Extruders, nozzlesOfExtruders),
                    })
                    .ToList(),
                ParseDouble(Metadata(p.Plate, "prediction")),
                ParseDouble(Metadata(p.Plate, "weight")))
            {
                PrinterModelId = Metadata(p.Plate, "printer_model_id")?.Trim() is { Length: > 0 } model ? model : null,
            })
            .ToList();

    // The extruder of each filament of the project, both counted from 1. The project settings have a list of their own,
    // filament_map, which can differ from what the plate was sliced with.
    // With a dynamic map no single nozzle can be relied on for a filament, so none is given.
    private static int[] ReadExtrudersOfFilaments(XElement plate) =>
        string.Equals(Metadata(plate, "enable_filament_dynamic_map"), "true", StringComparison.OrdinalIgnoreCase)
            ? []
            : Metadata(plate, "filament_maps")?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(ParseInt).ToArray() ?? [];

    // A printer with one nozzle has nothing to choose, so its files give no nozzle.
    private static int? NozzleOf(int filamentId, int[] extruders, IReadOnlyList<int> nozzlesOfExtruders) =>
        nozzlesOfExtruders.Count > 1
            && filamentId <= extruders.Length
            && extruders[filamentId - 1] is var extruder && extruder >= 1 && extruder <= nozzlesOfExtruders.Count
            ? nozzlesOfExtruders[extruder - 1]
            : null;

    // The nozzle of each of the slicer's extruders; empty when the settings do not say.
    private static List<int> ReadNozzlesOfExtruders(byte[]? projectSettings)
    {
        if (projectSettings is null)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(projectSettings);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("physical_extruder_map", out var map) || map.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var nozzles = new List<int>();
            foreach (var entry in map.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.String
                    || !int.TryParse(entry.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var nozzle))
                {
                    return [];
                }

                nozzles.Add(nozzle);
            }

            return nozzles;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string? Metadata(XElement plate, string key) =>
        plate.Elements("metadata").FirstOrDefault(m => (string?)m.Attribute("key") == key)?.Attribute("value")?.Value;

    private static int ParseInt(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : 0;

    private static double? ParseDouble(string? value) => Parse(value) is { } number && number > 0 ? number : null;

    // "NaN", "Infinity" and values too large to hold parse, but are not measurements and cannot be sent as JSON.
    private static double? Parse(string? value) =>
        double.TryParse(value?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number
            : null;

    // Null when no value is a number, so "not recorded" differs from zero.
    private static double? Sum(IEnumerable<string?> values)
    {
        var numbers = values.Select(Parse).OfType<double>().ToList();
        return numbers.Count > 0 && numbers.Sum() is var sum && double.IsFinite(sum) ? sum : null;
    }
}
