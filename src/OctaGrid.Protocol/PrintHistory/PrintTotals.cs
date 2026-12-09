namespace OctaGrid.Protocol.PrintHistory;

/// <summary>What a set of ended print jobs adds up to.</summary>
/// <param name="Completed">Jobs that finished.</param>
/// <param name="Failed">Jobs that failed.</param>
/// <param name="Cancelled">Jobs that were cancelled.</param>
/// <param name="Unknown">Jobs whose end was not seen, so how they ended is not known.</param>
/// <param name="PrintTime">The print time of the jobs whose print time is known, without pauses.</param>
/// <param name="JobsWithoutPrintTime">Jobs whose print time is not known, so <paramref name="PrintTime"/> leaves them out.</param>
/// <param name="FilamentUsedMm">
/// The filament used by the jobs whose printer measured it, in millimetres of filament; see <paramref name="JobsWithFilament"/>.
/// </param>
/// <param name="JobsWithFilament">Jobs whose filament use was measured.</param>
/// <param name="SuccessRate">
/// Completed jobs as a share of completed and failed ones, from 0 to 1; null when there are none. Cancelled jobs are
/// left out because cancelling is the user's choice, and jobs of unknown outcome because they may have gone either way.
/// </param>
public sealed record PrintTotals(
    int Completed,
    int Failed,
    int Cancelled,
    int Unknown,
    TimeSpan PrintTime,
    int JobsWithoutPrintTime,
    double FilamentUsedMm,
    int JobsWithFilament,
    double? SuccessRate);
