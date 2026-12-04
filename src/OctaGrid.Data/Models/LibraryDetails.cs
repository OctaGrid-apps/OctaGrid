using OctaGrid.Extensions.Models;

namespace OctaGrid.Data.Models;

/// <summary>What the slicer recorded in a library file. A value is null when the file does not say.</summary>
public sealed record LibraryDetails(
    string? MaterialType = null,
    double? NozzleDiameter = null,
    double? EstimatedTimeSeconds = null,
    double? FilamentWeightGrams = null)
{
    public IReadOnlyList<PrintPlate> Plates { get; init; } = [];
}
