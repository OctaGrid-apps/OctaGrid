using System.Globalization;
using OctaGrid.Extensions.Models;
using OctaGrid.PrintFiles;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>Which spool feeds each filament of a plate, as the start command takes it.</summary>
/// <param name="UseAms">False when the plate prints from the external spool.</param>
/// <param name="AmsMapping">
/// The tray id for each filament of the project, by filament number from 1 at index 0; -1 for filaments the plate
/// does not use. Empty when <paramref name="UseAms"/> is false.
/// </param>
internal sealed record BambuFilamentMapping(bool UseAms, IReadOnlyList<int> AmsMapping);

/// <summary>
/// Matches a plate's filaments to the loaded spools. A spool of another type prints the wrong material, so a filament
/// without a spool of its type stops the start. Colour only decides between spools of the right type: the exact colour,
/// else the AMS tray with the nearest one, else the external spool. The start dialog warns about a colour that differs.
/// Of equally good spools the lowest tray is used, and an AMS tray before the external spool.
/// </summary>
internal static class BambuFilamentMatcher
{
    private const string ExternalSpoolLabel = "External spool";

    /// <summary>Maps every filament of <paramref name="plate"/>, or says why it cannot.</summary>
    /// <param name="plate">The plate to print.</param>
    /// <param name="loaded">What the printer has loaded.</param>
    /// <param name="mapping">The mapping, when every filament has a spool.</param>
    /// <param name="problem">Why the plate cannot start, written for the user, when it cannot.</param>
    public static bool TryMatch(BambuPlate plate, BambuLoadedFilaments loaded, out BambuFilamentMapping mapping, out string problem)
    {
        mapping = new BambuFilamentMapping(false, []);
        problem = string.Empty;

        // Each filament of such a plate belongs to a nozzle, and a spool feeds only one of them. Matched by type alone,
        // a filament could print from the other nozzle's spool.
        if (loaded.HasSeveralExternalHolders)
        {
            problem = "OctaGrid cannot start prints on a printer with two nozzles yet. Start this one from Bambu Studio or on the printer's screen.";
            return false;
        }

        if (plate.Filaments.Count == 0)
        {
            problem = "The file does not say which filament the plate uses. Slice it again in Bambu Studio.";
            return false;
        }

        if (!loaded.HasAms)
        {
            return TryExternalOnly(plate, loaded, out mapping, out problem);
        }

        var trays = new int[plate.Filaments.Max(f => f.Id)];
        Array.Fill(trays, -1);
        var missing = new List<BambuPlateFilament>();
        foreach (var filament in plate.Filaments)
        {
            switch (Pick(filament, plate, loaded))
            {
                case null:
                    missing.Add(filament);
                    break;
                case { } spool when spool == loaded.ExternalSpool:
                    // Only a plate with one filament is offered the external spool, and then it is the whole mapping.
                    mapping = new BambuFilamentMapping(false, []);
                    return true;
                case { } tray:
                    trays[filament.Id - 1] = tray.TrayId;
                    break;
            }
        }

        if (missing.Count == 0)
        {
            mapping = new BambuFilamentMapping(true, trays);
            return true;
        }

        var types = string.Join(", ", missing.Select(f => f.Type).Distinct(StringComparer.OrdinalIgnoreCase));
        problem = missing.Count == 1
            ? $"No loaded spool is set to {types}. Load one in the AMS and set its type on the printer."
            : $"No loaded spools are set to {types}. Load them in the AMS and set their types on the printer.";
        if (loaded.HasAmsHt)
        {
            problem += " OctaGrid cannot print from an AMS HT yet.";
        }

        return false;
    }

    /// <summary>
    /// The plate's filaments for the start dialog, each with the spool it would print from: the one in
    /// <paramref name="mapping"/> when the plate matched, else the spool it would match alone. A spool whose colour
    /// differs from the file's carries a warning.
    /// </summary>
    public static IReadOnlyList<PlateFilament> Describe(BambuPlate plate, BambuLoadedFilaments loaded, BambuFilamentMapping? mapping) =>
        plate.Filaments
            .Select(f =>
            {
                var spool = mapping is null ? Pick(f, plate, loaded) : SpoolOf(f, loaded, mapping);
                // Without an AMS the printer feeds the external spool, even one it reports nothing about.
                var source = mapping is { UseAms: false } ? ExternalSpoolLabel : spool is null ? null : Label(spool, loaded);
                return new PlateFilament(f.Type, f.Color.Length > 0 ? f.Color : null, source) { Warning = ColourWarning(f, spool, source) };
            })
            .ToList();

    /// <summary>A tray as Bambu's own apps name it: the AMS unit's letter and the slot, such as "AMS A2".</summary>
    public static string TrayLabel(int trayId) => $"AMS {(char)('A' + trayId / 4)}{trayId % 4 + 1}";

    private static BambuTray? SpoolOf(BambuPlateFilament filament, BambuLoadedFilaments loaded, BambuFilamentMapping mapping)
    {
        if (!mapping.UseAms)
        {
            return loaded.ExternalSpool;
        }

        var trayId = mapping.AmsMapping[filament.Id - 1];
        return loaded.AmsTrays.FirstOrDefault(t => t.TrayId == trayId);
    }

    private static string Label(BambuTray spool, BambuLoadedFilaments loaded) =>
        spool == loaded.ExternalSpool ? ExternalSpoolLabel : TrayLabel(spool.TrayId);

    // The best spool of the filament's type. The external spool is offered only to a plate with one
    // filament: the start command feeds either the AMS or the external spool, never both. It goes before an AMS tray
    // only in the exact colour, because its setting is typed in by hand and may be left from an earlier spool.
    private static BambuTray? Pick(BambuPlateFilament filament, BambuPlate plate, BambuLoadedFilaments loaded)
    {
        var spools = plate.Filaments.Count == 1 && loaded.ExternalSpool is { } external
            ? loaded.AmsTrays.Append(external)
            : loaded.AmsTrays;
        return spools
            .Where(s => filament.Type.Length > 0 && string.Equals(filament.Type, s.Type, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => Distance(filament.Color, s.Color) != 0)
            .ThenBy(s => s == loaded.ExternalSpool)
            .ThenBy(s => Distance(filament.Color, s.Color))
            .ThenBy(s => s.TrayId)
            .FirstOrDefault();
    }

    private static bool TryExternalOnly(BambuPlate plate, BambuLoadedFilaments loaded, out BambuFilamentMapping mapping, out string problem)
    {
        mapping = new BambuFilamentMapping(false, []);
        problem = string.Empty;
        if (plate.Filaments.Count > 1)
        {
            problem = $"The plate uses {plate.Filaments.Count} filaments, and the printer has no AMS.";
            return false;
        }

        // Without an AMS the printer cannot tell what is loaded. A type set on the external spool is checked.
        var filament = plate.Filaments[0];
        if (loaded.ExternalSpool is { } external && !string.Equals(external.Type, filament.Type, StringComparison.OrdinalIgnoreCase))
        {
            problem = $"The plate prints with {filament.Type}, and the external spool is set to {external.Type}.";
            return false;
        }

        return true;
    }

    // Only a colour set on both sides can differ: an external spool often has none set.
    private static string? ColourWarning(BambuPlateFilament filament, BambuTray? spool, string? source) =>
        spool is not null && filament.Color.Length > 0 && spool.Color.Length > 0
            && !string.Equals(filament.Color, spool.Color, StringComparison.OrdinalIgnoreCase)
            ? $"The colour does not match: {source} is #{spool.Color}, the file asks for #{filament.Color}."
            : null;

    // Squared distance in RGB. A colour that is not known is as far as any colour can be, so a spool with a known
    // colour is preferred; two spools without colours are equally good.
    private static int Distance(string wanted, string loaded)
    {
        if (!TryParse(wanted, out var a))
        {
            return 0;
        }

        if (!TryParse(loaded, out var b))
        {
            return int.MaxValue;
        }

        var red = ((a >> 16) & 0xFF) - ((b >> 16) & 0xFF);
        var green = ((a >> 8) & 0xFF) - ((b >> 8) & 0xFF);
        var blue = (a & 0xFF) - (b & 0xFF);
        return (red * red) + (green * green) + (blue * blue);
    }

    private static bool TryParse(string color, out int rgb) =>
        int.TryParse(HexColor.Normalize(color), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb);
}
