namespace OctaGrid.Extensions.Models;

/// <summary>Which target temperatures the user may set, and when. The app and the agent apply the same rules.</summary>
public static class TemperatureRules
{
    /// <summary>The highest target any heater may have, in °C, whatever the printer reports.</summary>
    public const int MaxCelsius = 500;

    /// <summary>Whether a heater may be set to <paramref name="celsius"/>.</summary>
    /// <param name="celsius">The target in °C; 0 turns the heater off.</param>
    /// <param name="maxTarget">The heater's <see cref="TemperatureSensor.MaxTarget"/>.</param>
    /// <returns>False for a heater without a limit, a negative target, or one over the limit or <see cref="MaxCelsius"/>.</returns>
    public static bool IsAllowed(int celsius, int? maxTarget) =>
        maxTarget is { } max && celsius >= 0 && celsius <= Math.Min(max, MaxCelsius);

    /// <summary>
    /// Whether a target may be set while the printer is in <paramref name="state"/>: when it is ready, paused or printing.
    /// A heater cannot be turned off while printing.
    /// </summary>
    /// <param name="state">The state the printer last reported.</param>
    /// <param name="celsius">The target in °C; 0 turns the heater off.</param>
    /// <returns>True when the state allows this target.</returns>
    public static bool CanSetIn(UniversalPrinterState state, int celsius) =>
        state switch
        {
            UniversalPrinterState.Idle or UniversalPrinterState.Completed or UniversalPrinterState.Cancelled
                or UniversalPrinterState.Failed or UniversalPrinterState.Paused => true,
            UniversalPrinterState.Printing => celsius != 0,
            _ => false,
        };
}
