namespace OctaGrid.Extensions.Models;

/// <summary>
/// The <see cref="TemperatureSensor.Id"/>s to use for the nozzle and the bed of a printer with one tool, so the app can
/// keep their history and labels whichever connector reports them.
/// </summary>
public static class TemperatureSensorIds
{
    /// <summary>The nozzle heater of a printer with one tool.</summary>
    public const string Nozzle = "nozzle";

    /// <summary>The bed heater.</summary>
    public const string Bed = "bed";
}
