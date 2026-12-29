using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>A loaded spool as the start dialog lists it for a filament.</summary>
/// <param name="Reason">Why the filament cannot print from it; null when it can.</param>
/// <param name="IsOtherType">Whether its type is not the one the file asks for, or is not set. The user may still choose it.</param>
public sealed record SpoolOption(string Id, string Type, string? Color, string Label, string? Reason = null, bool IsOtherType = false)
{
    public bool IsUsable => Reason is null;

    /// <summary>The type, and what the printer reports as not set.</summary>
    public string Material => Type.Length == 0 ? "type not set" : Color is null ? $"{Type}, colour not set" : Type;

    /// <summary>The colour as a brush value ("#RRGGBB"), or null when none is set.</summary>
    public string? ColorHex => Color is null ? null : $"#{Color}";

    /// <summary>What a screen reader says and what typing in the list searches.</summary>
    public override string ToString() => Reason is null ? $"{Label}, {Material}" : $"{Label}, {Material}. {Reason}";

    /// <summary>
    /// Every loaded spool, with the reason beside each one the filament cannot print from: it has to feed the
    /// filament's tool, and an external one only prints a filament that has its tool to itself. This only decides what is
    /// offered; the connector checks the choice again.
    /// </summary>
    /// <param name="filament">The filament; one without a number of its own takes no chosen spool and gets an empty list.</param>
    /// <param name="plate">Every filament of the plate.</param>
    /// <param name="spools">What the printer has loaded.</param>
    public static IReadOnlyList<SpoolOption> For(PlateFilament filament, IReadOnlyList<PlateFilament> plate, IReadOnlyList<PrinterSpool> spools)
    {
        if (filament.Number is null || plate.Count(f => f.Number == filament.Number) > 1)
        {
            return [];
        }

        var sharesTool = plate.Count(f => f.ToolId == filament.ToolId) > 1;
        return spools.Select(s => new SpoolOption(s.Id, s.Type, s.Color, s.Label ?? s.Id, ReasonAgainst(s, filament, sharesTool),
            !string.Equals(s.Type, filament.Type, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    private static string? ReasonAgainst(PrinterSpool spool, PlateFilament filament, bool sharesTool) =>
        spool.ToolIds is { Count: 0 } ? "Connected to no nozzle"
        : spool.ToolIds is { } tools && !(filament.ToolId is { } tool && tools.Contains(tool)) ? "Feeds the other nozzle"
        : !spool.IsExternal || !sharesTool ? null
        : filament.ToolId is null ? "Only for a plate with one filament"
        : "Only when its nozzle prints one filament";
}
