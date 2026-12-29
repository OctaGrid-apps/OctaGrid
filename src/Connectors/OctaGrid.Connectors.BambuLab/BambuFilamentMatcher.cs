using System.Globalization;
using OctaGrid.Extensions.Models;
using OctaGrid.PrintFiles;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>Which spool feeds each filament of a plate, as the start command takes it.</summary>
/// <param name="UseAms">False when the plate prints from the external spool.</param>
/// <param name="AmsMapping">
/// The tray id for each filament of the project, by filament number from 1 at index 0; -1 for filaments the plate
/// does not use. Empty when <paramref name="UseAms"/> is false, unless <see cref="PerNozzle"/>.
/// </param>
internal sealed record BambuFilamentMapping(bool UseAms, IReadOnlyList<int> AmsMapping)
{
    /// <summary>
    /// Whether the printer has two nozzles. The mapping then also names the external holders, by their ids, and one
    /// print can feed from both the AMS and a holder.
    /// </summary>
    public bool PerNozzle { get; init; }

    /// <summary>The number of the filament that prints from the external spool of a printer with one nozzle; 0 when none does.</summary>
    public int ExternalFilamentId { get; init; }
}

/// <summary>
/// Matches a plate's filaments to the loaded spools. A spool of another type prints the wrong material, so a filament
/// without a spool of its type stops the start unless the user chooses the spools. Colour only decides between spools of the right type: the exact colour,
/// else the AMS tray with the nearest one, else the external spool.
/// Of equally good spools the lowest tray is used, and an AMS tray before the external spool. On a printer with two
/// nozzles only the spools that feed the filament's own nozzle count.
/// </summary>
internal static class BambuFilamentMatcher
{
    // The command lists every filament up to the highest number, which comes from the file and is not trusted.
    private const int MaxFilamentId = 1000;

    /// <summary>Why nothing can start while the reports have not said what is loaded.</summary>
    public const string SpoolsUnknownMessage = "The printer has not reported its spools yet. Try again in a moment.";

    private const string ExternalSpoolLabel = "External spool";

    /// <summary>
    /// As <see cref="TryMatch(BambuPlate, BambuLoadedFilaments, out BambuFilamentMapping, out string)"/>, but refuses a
    /// printer with two nozzles of a model whose start command is not known, one whose nozzles are not known yet, and a file
    /// sliced for another model.
    /// </summary>
    public static bool TryMatch(
        string productName, BambuPlate plate, BambuLoadedFilaments loaded, out BambuFilamentMapping mapping, out string problem)
    {
        if ((PrinterProblem(productName, loaded) ?? BambuModel.WrongModelProblem(plate.PrinterModelId, productName)) is { } modelProblem)
        {
            mapping = new BambuFilamentMapping(false, []);
            problem = modelProblem;
            return false;
        }

        return TryMatch(plate, loaded, out mapping, out problem);
    }

    /// <summary>
    /// Maps every filament of <paramref name="plate"/> to the spool the user chose for it, or says why it cannot: each
    /// spool must still hold what the user saw and be able to feed the filament. Its type is the user's decision, because
    /// slicers and printers name the same material differently.
    /// </summary>
    public static bool TryApply(
        string productName,
        BambuPlate plate,
        BambuLoadedFilaments loaded,
        IReadOnlyDictionary<int, SpoolChoice> choices,
        out BambuFilamentMapping mapping,
        out string problem)
    {
        mapping = new BambuFilamentMapping(false, []);
        problem = ChoiceProblem(productName, plate, loaded) ?? string.Empty;
        if (problem.Length > 0)
        {
            return false;
        }

        if (choices.Keys.Except(plate.Filaments.Select(f => f.Id)).Any())
        {
            problem = "A spool was chosen for a filament the plate does not use. Read the file again to choose the spools.";
            return false;
        }

        var externals = OfferedExternals(plate, loaded);
        var spools = new List<BambuTray>();
        foreach (var filament in plate.Filaments)
        {
            if (!choices.TryGetValue(filament.Id, out var choice))
            {
                problem = $"No spool was chosen for the {filament.Type} filament {filament.Id}. Choose one.";
                return false;
            }

            var spool = loaded.All().FirstOrDefault(s => loaded.SpoolId(s) == choice.SpoolId);
            if (spool is null || spool.Type != choice.Type || spool.Color != (choice.Color ?? string.Empty))
            {
                problem = $"The spool chosen for the {filament.Type} filament {filament.Id} was changed or removed. Choose a spool again.";
                return false;
            }

            if (!Feeding(filament, loaded, externals).Contains(spool))
            {
                problem = $"{Label(spool, loaded)} cannot feed the {filament.Type} filament {filament.Id} of this plate. Choose another spool.";
                return false;
            }

            spools.Add(spool);
        }

        mapping = Map(plate, loaded, spools);
        return true;
    }

    /// <summary>
    /// Whether the plate could print from spools the user chooses, now or once the right ones are loaded. Without an AMS
    /// there is a single spool, so not a plate with several filaments.
    /// </summary>
    public static bool CanChooseSpools(string productName, BambuPlate plate, BambuLoadedFilaments loaded) =>
        ChoiceProblem(productName, plate, loaded) is null
        && (loaded.HasAms || loaded.HasSeveralExternalHolders || plate.Filaments.Count == 1);

    // Why no choice of spools can start the plate. A choice names its filament by number, so a repeated number would give
    // two filaments one choice.
    private static string? ChoiceProblem(string productName, BambuPlate plate, BambuLoadedFilaments loaded) =>
        PrinterProblem(productName, loaded)
        ?? BambuModel.WrongModelProblem(plate.PrinterModelId, productName)
        ?? PlateProblem(plate, loaded)
        ?? (plate.Filaments.DistinctBy(f => f.Id).Count() < plate.Filaments.Count
            ? "The file's filament list is damaged. Slice it again."
            : null);

    // Why the printer cannot start any plate, whatever is loaded.
    private static string? PrinterProblem(string productName, BambuLoadedFilaments loaded) =>
        loaded.HasSeveralExternalHolders && !BambuModel.CanStartWithTwoNozzles(productName)
            ? "OctaGrid cannot start prints on this printer with two nozzles yet. Start this one from your slicer or on the printer's screen."
        : !BambuModel.KnowsNozzles(productName, loaded) ? SpoolsUnknownMessage
        : null;

    // Why the file's own filament list cannot be mapped.
    private static string? PlateProblem(BambuPlate plate, BambuLoadedFilaments loaded) =>
        plate.Filaments.Count == 0 ? "The file does not say which filament the plate uses. Slice it again."
        : plate.Filaments.Any(f => f.Id > MaxFilamentId) ? "The file's filament list is damaged. Slice it again."
        : plate.Filaments.Any(f => f.Type.Length == 0) && (loaded.HasAms || loaded.HasSeveralExternalHolders || loaded.ExternalSpool is not null)
            ? "The file does not say which type each filament is. Slice it again."
        : loaded.HasSeveralExternalHolders && plate.Filaments.Any(f => f.Nozzle is not (0 or 1))
            ? "The file does not say which nozzle prints each filament. Slice it again for this printer."
        : null;

    // The start command's mapping for a spool per filament, in the plate's order.
    private static BambuFilamentMapping Map(BambuPlate plate, BambuLoadedFilaments loaded, IReadOnlyList<BambuTray> spools)
    {
        var perNozzle = loaded.HasSeveralExternalHolders;
        if (!perNozzle && spools.Any(loaded.IsExternal))
        {
            // Only a plate with one filament is offered the external spool, and then it is the whole mapping.
            return new BambuFilamentMapping(false, []) { ExternalFilamentId = plate.Filaments[0].Id };
        }

        var trays = new int[plate.Filaments.Max(f => f.Id)];
        Array.Fill(trays, -1);
        for (var i = 0; i < spools.Count; i++)
        {
            trays[plate.Filaments[i].Id - 1] = spools[i].TrayId;
        }

        return new BambuFilamentMapping(!spools.All(loaded.IsExternal), trays) { PerNozzle = perNozzle };
    }

    /// <summary>Maps every filament of <paramref name="plate"/>, or says why it cannot.</summary>
    /// <param name="plate">The plate to print.</param>
    /// <param name="loaded">What the printer has loaded.</param>
    /// <param name="mapping">The mapping, when every filament has a spool.</param>
    /// <param name="problem">Why the plate cannot start, written for the user, when it cannot.</param>
    public static bool TryMatch(BambuPlate plate, BambuLoadedFilaments loaded, out BambuFilamentMapping mapping, out string problem)
    {
        mapping = new BambuFilamentMapping(false, []);
        problem = PlateProblem(plate, loaded) ?? string.Empty;
        if (problem.Length > 0)
        {
            return false;
        }

        if (loaded.HasSeveralExternalHolders)
        {
            return TryMatchPerNozzle(plate, loaded, out mapping, out problem);
        }

        if (!loaded.HasAms)
        {
            return TryExternalOnly(plate, loaded, out mapping, out problem);
        }

        var spools = new List<BambuTray>();
        var missing = new List<BambuPlateFilament>();
        var externals = OfferedExternals(plate, loaded);
        foreach (var filament in plate.Filaments)
        {
            if (Pick(filament, loaded, externals) is { } spool)
            {
                spools.Add(spool);
            }
            else
            {
                missing.Add(filament);
            }
        }

        if (missing.Count == 0)
        {
            mapping = Map(plate, loaded, spools);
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
    /// <paramref name="mapping"/> when the plate matched, else the spool it would match alone.
    /// </summary>
    public static IReadOnlyList<PlateFilament> Describe(BambuPlate plate, BambuLoadedFilaments loaded, BambuFilamentMapping? mapping)
    {
        var externals = OfferedExternals(plate, loaded);
        return plate.Filaments
            .Select(f =>
            {
                var spool = mapping is null ? Pick(f, loaded, externals) : SpoolOf(f, loaded, mapping);
                // Without an AMS the printer feeds the external spool, even one it reports nothing about.
                var source = mapping is { UseAms: false, PerNozzle: false } ? ExternalSpoolLabel : spool is null ? null : Label(spool, loaded);
                return new PlateFilament(ShownType(f.Type), f.Color.Length > 0 ? f.Color : null, source)
                {
                    Number = f.Id,
                    ToolId = loaded.HasSeveralExternalHolders && f.Nozzle is { } nozzle ? BambuExtruders.ToolId(nozzle) : null,
                    SpoolId = spool is null ? null : loaded.SpoolId(spool),
                    SpoolColor = spool is { Color.Length: > 0 } ? spool.Color : null,
                };
            })
            .ToList();
    }

    /// <summary>Whether the plate still prints as the user was shown.</summary>
    /// <param name="shown">The filaments the start dialog showed.</param>
    /// <param name="now">The filaments as <see cref="Describe"/> gives them now.</param>
    /// <param name="fileOnly">Compares only what the file asks for, not the matched spools.</param>
    public static bool IsAsShown(IReadOnlyList<PlateFilament> shown, IReadOnlyList<PlateFilament> now, bool fileOnly) =>
        fileOnly
            ? shown.Select(f => (f.Number, f.Type, f.Color, f.ToolId)).SequenceEqual(now.Select(f => (f.Number, f.Type, f.Color, f.ToolId)))
            : shown.SequenceEqual(now);

    // Half a surrogate pair would come back from the client as another character, and the start would be refused as changed.
    private static string ShownType(string type) =>
        type.Length <= PlateFilament.MaxTextLength ? type
        : type[..(char.IsHighSurrogate(type[PlateFilament.MaxTextLength - 1]) ? PlateFilament.MaxTextLength - 1 : PlateFilament.MaxTextLength)];

    /// <summary>A tray as Bambu's own apps name it: the AMS unit's letter and the slot, such as "AMS A2".</summary>
    public static string TrayLabel(int trayId) => $"AMS {(char)('A' + trayId / 4)}{trayId % 4 + 1}";

    private static BambuTray? SpoolOf(BambuPlateFilament filament, BambuLoadedFilaments loaded, BambuFilamentMapping mapping)
    {
        if (!mapping.UseAms && !mapping.PerNozzle)
        {
            return loaded.ExternalSpool;
        }

        var trayId = mapping.AmsMapping[filament.Id - 1];
        return loaded.AmsTrays.Concat(loaded.NozzleSpools).FirstOrDefault(t => t.TrayId == trayId);
    }

    /// <summary>Where the spool is, as the start dialog names it.</summary>
    public static string Label(BambuTray spool, BambuLoadedFilaments loaded) =>
        spool == loaded.ExternalSpool ? ExternalSpoolLabel
        : loaded.NozzleSpools.Contains(spool) ? $"{ExternalSpoolLabel} ({NozzleName(spool.Nozzle)})"
        : TrayLabel(spool.TrayId);

    private static string NozzleName(int? nozzle) => nozzle == 0 ? "right" : "left";

    // The external spools the plate can print from. On a printer with one nozzle that takes a plate with one filament: the
    // start command feeds either the AMS or the external spool, never both. With two nozzles a holder has one spool, so it can
    // feed its nozzle only when the plate uses that nozzle for a single filament. Worked out once per plate: the file decides
    // how long the filament list is.
    private static IReadOnlyList<BambuTray> OfferedExternals(BambuPlate plate, BambuLoadedFilaments loaded) =>
        loaded.HasSeveralExternalHolders ? [.. loaded.NozzleSpools.Where(s => plate.Filaments.Count(f => f.Nozzle == s.Nozzle) == 1)]
        : plate.Filaments.Count == 1 && loaded.ExternalSpool is { } external ? [external]
        : [];

    // The spools the filament is matched to without asking.
    private static IEnumerable<BambuTray> Candidates(BambuPlateFilament filament, BambuLoadedFilaments loaded, IReadOnlyList<BambuTray> externals) =>
        Feeding(filament, loaded, externals)
            .Where(s => filament.Type.Length > 0 && string.Equals(filament.Type, s.Type, StringComparison.OrdinalIgnoreCase));

    // The spools that can reach the filament's nozzle, whatever they hold.
    private static IEnumerable<BambuTray> Feeding(BambuPlateFilament filament, BambuLoadedFilaments loaded, IReadOnlyList<BambuTray> externals)
    {
        var external = External(filament, loaded, externals);
        var trays = loaded.HasSeveralExternalHolders
            ? loaded.AmsTrays.Where(t => t.Nozzle is not null && t.Nozzle == filament.Nozzle)
            : loaded.AmsTrays;
        return external is null ? trays : trays.Append(external);
    }

    private static BambuTray? External(BambuPlateFilament filament, BambuLoadedFilaments loaded, IReadOnlyList<BambuTray> externals) =>
        loaded.HasSeveralExternalHolders
            ? externals.FirstOrDefault(s => s.Nozzle == filament.Nozzle)
            : externals is [var first, ..] ? first : null;

    // The best spool of the filament's type. An external spool goes before an AMS tray only in the exact colour, because its
    // setting is typed in by hand and may be left from an earlier spool.
    private static BambuTray? Pick(BambuPlateFilament filament, BambuLoadedFilaments loaded, IReadOnlyList<BambuTray> externals)
    {
        var external = External(filament, loaded, externals);
        return Candidates(filament, loaded, externals)
            .OrderBy(s => Distance(filament.Color, s.Color) != 0)
            .ThenBy(s => s == external)
            .ThenBy(s => Distance(filament.Color, s.Color))
            .ThenBy(s => s.TrayId)
            .FirstOrDefault();
    }

    private static bool TryMatchPerNozzle(BambuPlate plate, BambuLoadedFilaments loaded, out BambuFilamentMapping mapping, out string problem)
    {
        mapping = new BambuFilamentMapping(false, []) { PerNozzle = true };
        problem = string.Empty;
        var spools = new List<BambuTray>();
        var externals = OfferedExternals(plate, loaded);
        foreach (var filament in plate.Filaments)
        {
            if (Pick(filament, loaded, externals) is not { } spool)
            {
                var sharing = plate.Filaments.Count(f => f.Nozzle == filament.Nozzle);
                problem = sharing == 1
                    ? $"No spool set to {filament.Type} feeds the {NozzleName(filament.Nozzle)} nozzle. Load one and set its type on the printer."
                    : $"The plate prints {sharing} filaments with the {NozzleName(filament.Nozzle)} nozzle, and no AMS tray set to {filament.Type} feeds it.";
                if (loaded.HasAmsHt)
                {
                    problem += " OctaGrid cannot print from an AMS HT yet.";
                }

                return false;
            }

            spools.Add(spool);
        }

        mapping = Map(plate, loaded, spools);
        return true;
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

        mapping = new BambuFilamentMapping(false, []) { ExternalFilamentId = filament.Id };
        return true;
    }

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
