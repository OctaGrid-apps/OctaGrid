namespace OctaGrid.Extensions.Models;

/// <summary>
/// Suggested icon names for common actions. <see cref="PrinterActionDescriptor.Icon"/> takes the name of any Fluent UI
/// System icon in 20px regular (<see href="https://icon-sets.iconify.design/fluent/"/>), without its size and style;
/// these are only a starting point.
/// </summary>
public static class PrinterActionIcons
{
    /// <summary>A light.</summary>
    public const string Light = "lightbulb";

    /// <summary>Power on or off.</summary>
    public const string Power = "power";

    /// <summary>Heating, such as preheating the bed.</summary>
    public const string Temperature = "temperature";

    /// <summary>Cooling, such as a fan.</summary>
    public const string Cool = "weather-snowflake";

    /// <summary>Homing the axes.</summary>
    public const string Home = "home";

    /// <summary>Loading or unloading filament.</summary>
    public const string Filament = "drop";

    /// <summary>Cleaning or wiping the nozzle.</summary>
    public const string Clean = "broom";

    /// <summary>Cutting the filament.</summary>
    public const string Cut = "cut";

    /// <summary>Calibrating or levelling.</summary>
    public const string Calibrate = "gauge";

    /// <summary>A camera.</summary>
    public const string Camera = "camera";

    /// <summary>A macro or script whose purpose the connector does not know.</summary>
    public const string Macro = "code";

    /// <summary>A sound or an alert.</summary>
    public const string Alert = "alert";
}
