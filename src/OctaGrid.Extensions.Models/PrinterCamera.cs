namespace OctaGrid.Extensions.Models;

/// <summary>
/// A printer's camera and how its pictures have to be turned to be shown upright: rotated by <see cref="Rotation"/>
/// first, then mirrored.
/// </summary>
public sealed record PrinterCamera
{
    /// <summary>Clockwise rotation in degrees: 0, 90, 180 or 270. Any other value is shown as 0.</summary>
    public int Rotation { get; init; }

    /// <summary>Mirror the picture left to right.</summary>
    public bool FlipHorizontal { get; init; }

    /// <summary>Mirror the picture top to bottom.</summary>
    public bool FlipVertical { get; init; }
}
