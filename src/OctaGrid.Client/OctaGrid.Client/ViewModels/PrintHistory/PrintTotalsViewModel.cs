using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Client.ViewModels;

/// <summary>What a set of ended prints adds up to, as the statistics show it: in all, per printer or per material.</summary>
public sealed class PrintTotalsViewModel
{
    public PrintTotalsViewModel(string name, PrintTotals totals, Guid? printerId = null, string? material = null)
    {
        Name = name;
        Totals = totals;
        PrinterId = printerId;
        Material = material;
    }

    /// <summary>The printer these totals are for, when they are a printer's.</summary>
    public Guid? PrinterId { get; }

    /// <summary>The material these totals are for, when they are a known material's.</summary>
    public string? Material { get; }

    /// <summary>The history can be filtered to what these totals are for: a printer or a known material.</summary>
    public bool CanFilter => PrinterId is not null || Material is not null;

    /// <summary>The printer or material, or empty for the overall totals.</summary>
    public string Name { get; }

    public PrintTotals Totals { get; }

    public int Prints => Totals.Completed + Totals.Failed + Totals.Cancelled + Totals.Unknown;

    /// <summary>Completed out of completed, failed and cancelled, such as "92%"; "—" when none of those ended.</summary>
    public string SuccessRateText => Totals.SuccessRate is { } rate ? PrintHistoryText.Percent(rate) : PrintHistoryText.NotKnown;

    public string PrintTimeText => PrintHistoryText.Duration(Totals.PrintTime) ?? "0m";

    /// <summary>The filament used, in grams when any are known, marked when some are estimated.</summary>
    public string FilamentText
    {
        get
        {
            var grams = Totals.MeasuredFilamentGrams + Totals.EstimatedFilamentGrams;
            if (PrintHistoryText.Weight(grams) is { } weight)
            {
                return Totals.EstimatedFilamentGrams > 0 ? $"{PrintHistoryText.EstimatePrefix}{weight}" : weight;
            }

            return PrintHistoryText.Length(Totals.FilamentUsedMm) ?? PrintHistoryText.NotKnown;
        }
    }

    /// <summary>How much of <see cref="FilamentText"/> is estimated, such as "32 g estimated"; null when none is.</summary>
    public string? EstimatedFilamentText =>
        PrintHistoryText.Weight(Totals.EstimatedFilamentGrams) is { } estimated ? $"{estimated} estimated" : null;

    /// <summary>The outcomes that happened, such as "8 completed • 1 failed"; "No prints" when none ended.</summary>
    public string OutcomesText
    {
        get
        {
            var parts = new (int Count, string Name)[]
                {
                    (Totals.Completed, "completed"), (Totals.Failed, "failed"), (Totals.Cancelled, "cancelled"),
                    (Totals.Unknown, "outcome unknown"),
                }
                .Where(p => p.Count > 0)
                .Select(p => $"{p.Count} {p.Name}")
                .ToList();
            return parts.Count > 0 ? string.Join(" • ", parts) : "No prints";
        }
    }

    /// <summary>What the success rate is out of, such as "9 of 11 finished prints completed".</summary>
    public string SuccessRateNote
    {
        get
        {
            var finished = Totals.Completed + Totals.Failed + Totals.Cancelled;
            return finished > 0 ? $"{Totals.Completed} of {finished} finished prints completed" : "No finished prints";
        }
    }

    /// <summary>How the filament total was found: partly estimated, measured, or not reported at all.</summary>
    public string FilamentNote =>
        EstimatedFilamentText
        ?? (FilamentText == PrintHistoryText.NotKnown ? "Not reported by the printers" : "Measured by the printers");
}
