namespace OctaGrid.Extensions.Models;

/// <summary>When and how far the user may extrude or retract filament by hand. The app and the agent apply the same rules.</summary>
public static class ExtrusionRules
{
    /// <summary>The length of one command, in millimetres of filament.</summary>
    public const int DistanceMm = 10;

    /// <summary>How far below its target, in °C, a nozzle may be. Further below, it is still heating.</summary>
    public const int MaxBelowTarget = 10;

    /// <summary>Whether one command may move the filament by <paramref name="distanceMm"/>.</summary>
    /// <param name="distanceMm">The length in millimetres; negative to retract.</param>
    /// <returns>True for <see cref="DistanceMm"/> and its negative.</returns>
    public static bool IsAllowed(int distanceMm) => distanceMm == DistanceMm || distanceMm == -DistanceMm;

    /// <summary>Whether filament may be moved while the printer is in <paramref name="state"/>: when it is ready or paused.</summary>
    /// <param name="state">The state the printer last reported.</param>
    /// <returns>True when the state allows it.</returns>
    public static bool CanExtrudeIn(UniversalPrinterState state) =>
        state is UniversalPrinterState.Paused || MotionRules.CanMoveIn(state);

    /// <summary>The nozzle that filament would be moved through.</summary>
    /// <param name="telemetry">The printer's last snapshot.</param>
    /// <returns>
    /// The nozzle of the active tool, or the only nozzle of a printer without tools; null when there is none or more than one.
    /// </returns>
    public static TemperatureSensor? ActiveNozzle(PrinterTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);

        // The agent asks before the snapshot is cleaned, so a connector's null lists and entries can still be in it.
        var tools = telemetry.Tools ?? [];
        var nozzles = (telemetry.Temperatures ?? [])
            .Where(s => s is { Role: TemperatureRole.Nozzle })
            .Where(s => tools.Count == 0 || tools.Any(t => t is { IsActive: true } && t.Id == s.ToolId))
            .Take(2)
            .ToList();
        return nozzles.Count == 1 ? nozzles[0] : null;
    }

    /// <summary>The temperature a nozzle needs before filament may be moved through it.</summary>
    /// <param name="nozzle">The nozzle.</param>
    /// <returns>
    /// Its <see cref="TemperatureSensor.MinExtrudeTemperature"/> or, when higher, <see cref="MaxBelowTarget"/> below its
    /// target; null when it cannot extrude.
    /// </returns>
    public static double? RequiredTemperature(TemperatureSensor nozzle)
    {
        ArgumentNullException.ThrowIfNull(nozzle);

        return nozzle.MinExtrudeTemperature is >= 0 and <= TemperatureRules.MaxCelsius and var min
            ? Math.Max(min, (nozzle.Target ?? 0) - MaxBelowTarget)
            : null;
    }

    /// <summary>Whether the nozzle is hot enough to move filament through it.</summary>
    /// <param name="nozzle">The nozzle.</param>
    /// <returns>False also when its temperature is not known or it cannot extrude.</returns>
    public static bool IsHotEnough(TemperatureSensor nozzle) => 
        RequiredTemperature(nozzle) is { } required && nozzle.Current is { } current && double.IsFinite(current) && current >= required;
}
