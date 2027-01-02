namespace OctaGrid.Extensions.Models;

/// <summary>The limits for extruding and retracting filament by hand, shared by the client and the agent.</summary>
public static class ExtrusionRules
{
    /// <summary>The length of filament moved by one command, in millimetres.</summary>
    public const int DistanceMm = 10;

    /// <summary>The largest difference, in °C, by which a nozzle may be below its target. Beyond it the nozzle is still heating.</summary>
    public const int MaxBelowTarget = 10;

    /// <summary>Whether <paramref name="distanceMm"/> is a permitted length for one command.</summary>
    /// <param name="distanceMm">The length in millimetres; negative to retract.</param>
    /// <returns>True for <see cref="DistanceMm"/> and its negative.</returns>
    public static bool IsAllowed(int distanceMm) => distanceMm == DistanceMm || distanceMm == -DistanceMm;

    /// <summary>Whether filament may be moved while the printer is in <paramref name="state"/>.</summary>
    /// <param name="state">The state the printer last reported.</param>
    /// <returns>True when the printer is ready or paused.</returns>
    public static bool CanExtrudeIn(UniversalPrinterState state) =>
        state is UniversalPrinterState.Paused || MotionRules.CanMoveIn(state);

    /// <summary>Finds the nozzle through which an extrusion command moves filament.</summary>
    /// <param name="telemetry">The printer's last snapshot.</param>
    /// <returns>
    /// The nozzle of the active tool, or the only nozzle of a printer without tools; null when there is no single such nozzle.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="telemetry"/> is null.</exception>
    public static TemperatureSensor? ActiveNozzle(PrinterTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);

        // The agent passes snapshots that are not sanitized yet, so lists and entries can be null.
        var tools = (telemetry.Tools ?? []).Where(t => t is not null).ToList();
        var nozzles = (telemetry.Temperatures ?? [])
            .Where(s => s is { Role: TemperatureRole.Nozzle })
            .Where(s => tools.Count == 0 || tools.Any(t => t.IsActive && t.Id == s.ToolId))
            .Take(2)
            .ToList();
        return nozzles.Count == 1 ? nozzles[0] : null;
    }

    /// <summary>The lowest temperature, in °C, at which filament may be moved through a nozzle.</summary>
    /// <param name="nozzle">The nozzle.</param>
    /// <returns>
    /// The higher of <see cref="TemperatureSensor.MinExtrudeTemperature"/> and the target less <see cref="MaxBelowTarget"/>;
    /// null when the nozzle does not support extrusion.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="nozzle"/> is null.</exception>
    public static double? RequiredTemperature(TemperatureSensor nozzle)
    {
        ArgumentNullException.ThrowIfNull(nozzle);

        return nozzle.MinExtrudeTemperature is >= 0 and <= TemperatureRules.MaxCelsius and var min
            ? Math.Max(min, (nozzle.Target ?? 0) - MaxBelowTarget)
            : null;
    }

    /// <summary>Whether a nozzle has reached its <see cref="RequiredTemperature"/>.</summary>
    /// <param name="nozzle">The nozzle.</param>
    /// <returns>True when it has; false when its temperature is unknown or it does not support extrusion.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="nozzle"/> is null.</exception>
    public static bool IsHotEnough(TemperatureSensor nozzle) =>
        RequiredTemperature(nozzle) is { } required && nozzle.Current is { } current && double.IsFinite(current) && current >= required;
}
