namespace OctaGrid.Extensions.Models;

/// <summary>
/// The icon keys a <see cref="PrinterActionDescriptor.Icon"/> can name. The app draws each from its own icon set; it
/// shows a generic icon for a key that is not on this list, so a connector can use a newer key without breaking an older
/// app.
/// </summary>
public static class PrinterActionIcons
{
    /// <summary>A light.</summary>
    public const string Light = "light";

    /// <summary>Power on or off.</summary>
    public const string Power = "power";

    /// <summary>Heating, such as preheating the bed.</summary>
    public const string Temperature = "temperature";

    /// <summary>Cooling, such as a fan.</summary>
    public const string Cool = "cool";

    /// <summary>Homing the axes.</summary>
    public const string Home = "home";

    /// <summary>Loading or unloading filament.</summary>
    public const string Filament = "filament";

    /// <summary>Cleaning or wiping the nozzle.</summary>
    public const string Clean = "clean";

    /// <summary>Cutting the filament.</summary>
    public const string Cut = "cut";

    /// <summary>Calibrating or levelling.</summary>
    public const string Calibrate = "calibrate";

    /// <summary>A camera.</summary>
    public const string Camera = "camera";

    /// <summary>A macro or script whose purpose the connector does not know.</summary>
    public const string Macro = "macro";

    /// <summary>A sound or an alert.</summary>
    public const string Alert = "alert";
}
