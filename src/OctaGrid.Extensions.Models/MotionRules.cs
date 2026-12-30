using System.Text.Json.Serialization;

namespace OctaGrid.Extensions.Models;

/// <summary>An axis of the printer that the user can move by hand.</summary>
[JsonConverter(typeof(WireEnumConverter<MotionAxis>))]
public enum MotionAxis
{
    /// <summary>The X axis.</summary>
    X = 0,

    /// <summary>The Y axis.</summary>
    Y = 1,

    /// <summary>The Z axis.</summary>
    Z = 2,
}

/// <summary>What a manual move may be. The app and the agent apply the same rules.</summary>
public static class MotionRules
{
    /// <summary>The longest move of the Z axis, in millimetres.</summary>
    public const double MaxZDistanceMm = 10;

    /// <summary>The distances of one move, in millimetres, in either direction.</summary>
    public static IReadOnlyList<double> Steps { get; } = Array.AsReadOnly([0.1, 1, 10, 50]);

    /// <summary>Whether one move of <paramref name="axis"/> by <paramref name="distanceMm"/> is allowed.</summary>
    /// <param name="axis">The axis to move.</param>
    /// <param name="distanceMm">The signed distance: one of <see cref="Steps"/>, or its negative.</param>
    /// <returns>False for an unknown axis, another distance, or a Z move over <see cref="MaxZDistanceMm"/>.</returns>
    public static bool IsAllowed(MotionAxis axis, double distanceMm) =>
        Enum.IsDefined(axis)
        && Steps.Contains(Math.Abs(distanceMm))
        && (axis != MotionAxis.Z || Math.Abs(distanceMm) <= MaxZDistanceMm);

    /// <summary>
    /// Whether the user may move or home the printer in <paramref name="state"/>: connected and with no job running,
    /// paused or stopped by an error.
    /// </summary>
    /// <param name="state">The state the printer last reported.</param>
    /// <returns>True for a printer that is ready.</returns>
    public static bool CanMoveIn(UniversalPrinterState state) =>
        state is UniversalPrinterState.Idle or UniversalPrinterState.Completed
            or UniversalPrinterState.Cancelled or UniversalPrinterState.Failed;
}
