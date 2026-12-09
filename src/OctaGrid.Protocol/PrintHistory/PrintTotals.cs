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
    double? SuccessRate)
{
    /// <summary>The filament, in grams, of the jobs whose use comes from the length their printer measured.</summary>
    public double MeasuredFilamentGrams { get; init; }

    /// <summary>
    /// The filament, in grams, of the jobs whose use is estimated from the planned weight and how far they got; shown as
    /// an estimate.
    /// </summary>
    public double EstimatedFilamentGrams { get; init; }

    /// <summary>
    /// Jobs whose filament use in grams is not known, so <see cref="MeasuredFilamentGrams"/> and
    /// <see cref="EstimatedFilamentGrams"/> leave them out.
    /// </summary>
    public int JobsWithoutFilamentGrams { get; init; }
}
