using CommunityToolkit.Mvvm.ComponentModel;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Client.ViewModels;

/// <summary>A print job as a row of the history.</summary>
public partial class PrintJobRowViewModel : ViewModelBase
{
    private const string Separator = " • ";

    public PrintJobRowViewModel(PrintJobResponse job)
    {
        Job = job;
    }

    public PrintJobResponse Job { get; }

    /// <summary>The picture of what was printed, once it is loaded; empty shows the placeholder.</summary>
    [ObservableProperty]
    public partial byte[] PictureData { get; set; } = [];

    public string FileName => Job.PrinterFileName ?? Job.FileName ?? "Unknown file";

    public string PrinterName => Job.PrinterName;

    /// <summary>When it started, in local time; marked when the start was not seen and is only the best known.</summary>
    public string StartedText =>
        Job.StartObserved || Job.StartedAtFromElapsed
            ? PrintHistoryText.Moment(Job.StartedAt)
            : $"{PrintHistoryText.EstimatePrefix}{PrintHistoryText.Moment(Job.StartedAt)}";

    /// <summary>How long it printed, pauses left out; "Not known" when the printer did not say and the ends were not seen.</summary>
    public string DurationText => PrintHistoryText.Duration(Job.PrintDuration) ?? PrintHistoryText.NotKnown;

    /// <summary>An ended print on a printer that still exists, which can be offered to be printed again.</summary>
    public bool CanRepeat => Job.Outcome is not null && Job.PrinterId is not null && !string.IsNullOrEmpty(Job.FileName);

    public string OutcomeText => Job.Outcome switch
    {
        null => "Printing",
        PrintOutcome.Completed => "Completed",
        PrintOutcome.Failed => "Failed",
        PrintOutcome.Cancelled => "Cancelled",
        _ => "Ended",
    };

    /// <summary>The outcome with how far the print got when it did not complete, such as "Failed at 62%".</summary>
    public string StatusText => ProgressText is { } progress ? $"{OutcomeText} at {progress}" : OutcomeText;

    /// <summary>Where and when it was printed, such as "Voron • 10.12.2026 14:05 • Started from OctaGrid".</summary>
    public string DetailsText =>
        string.Join(Separator, new[] { PrinterName, StartedText, StartText }.Where(p => p is not null));

    /// <summary>The printer state whose colours the outcome is shown in.</summary>
    public UniversalPrinterState OutcomeState => Job.Outcome switch
    {
        null => UniversalPrinterState.Printing,
        PrintOutcome.Completed => UniversalPrinterState.Completed,
        PrintOutcome.Failed => UniversalPrinterState.Failed,
        PrintOutcome.Cancelled => UniversalPrinterState.Cancelled,
        _ => UniversalPrinterState.Idle,
    };

    /// <summary>How far a print that did not complete got, such as "62%"; null for a completed or running one.</summary>
    // A running job's kept progress is updated only when the printer's state changes, so it would stay at its start.
    public string? ProgressText =>
        Job.Outcome is { } outcome && outcome != PrintOutcome.Completed && Job.Progress is { } progress
            ? PrintHistoryText.Percent(progress)
            : null;

    /// <summary>The filament used: grams when known, marked when estimated; otherwise the length measured; "—" when neither is known.</summary>
    public string FilamentText =>
        Job.FilamentUsedGrams is { } grams && PrintHistoryText.Weight(grams) is { } weight
            ? IsFilamentEstimated ? $"{PrintHistoryText.EstimatePrefix}{weight}" : weight
            : PrintHistoryText.Length(Job.FilamentUsedMm) ?? PrintHistoryText.NotKnown;

    /// <summary>Where the filament figure comes from when it is not measured, or what the slicer expected.</summary>
    public string? FilamentNote =>
        IsFilamentEstimated
            ? "Estimated from the file"
            : PrintFileText.Weight(Job.PlannedFilamentGrams) is { } planned ? $"Slicer estimate {planned}" : null;

    /// <summary>What <see cref="FilamentNote" /> means, for its tooltip.</summary>
    public string FilamentNoteTip =>
        IsFilamentEstimated
            ? "This printer does not measure filament: the slicer's weight times how far the print got."
            : "The filament weight the slicer wrote into the file.";

    /// <summary>The print time the slicer expected, such as "Slicer estimate 1h 5m"; null when the file did not say.</summary>
    public string? DurationNote =>
        PrintHistoryText.Duration(Job.PlannedDuration) is { } planned ? $"Slicer estimate {planned}" : null;

    public bool IsFilamentEstimated => Job.FilamentUsedEstimated == true && Job.FilamentUsedGrams is not null;

    public string? MaterialText => Job.MaterialType;

    /// <summary>The filaments' colours as "#RRGGBB", for swatches.</summary>
    public IReadOnlyList<string> Colors => [.. Job.Colors.Select(c => $"#{c}")];

    public bool HasColors => Job.Colors.Count > 0;

    public string? FailureMessage => Job.FailureMessage;

    /// <summary>How it was started, such as "Started from OctaGrid, plate 2"; null for a print started at the printer.</summary>
    public string? StartText =>
        Job.StartedByOctaGrid
            ? Job.StartedPlate is { } plate ? $"Started from OctaGrid, plate {plate}" : "Started from OctaGrid"
            : null;

    /// <summary>Everything the row shows, for a screen reader.</summary>
    public string AccessibleName =>
        string.Join(", ", new[] { FileName, StatusText, DetailsText, $"print time {DurationText}", $"filament {FilamentText}", MaterialText, FailureMessage }
            .Where(p => !string.IsNullOrEmpty(p)));
}
