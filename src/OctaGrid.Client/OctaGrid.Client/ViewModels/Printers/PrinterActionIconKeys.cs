using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>The Fluent icon each <see cref="PrinterActionIcons" /> key is drawn with.</summary>
public static class PrinterActionIconKeys
{
    /// <summary>Shown for an action without an icon, or with a key this app does not know.</summary>
    public const string Generic = "fluent:flash-20-regular";

    private static readonly Dictionary<string, string> ByKey = new(StringComparer.Ordinal)
    {
        [PrinterActionIcons.Light] = "fluent:lightbulb-20-regular",
        [PrinterActionIcons.Power] = "fluent:power-20-regular",
        [PrinterActionIcons.Temperature] = "fluent:temperature-20-regular",
        [PrinterActionIcons.Cool] = "fluent:weather-snowflake-20-regular",
        [PrinterActionIcons.Home] = "fluent:home-20-regular",
        [PrinterActionIcons.Filament] = "fluent:drop-20-regular",
        [PrinterActionIcons.Clean] = "fluent:broom-20-regular",
        [PrinterActionIcons.Cut] = "fluent:cut-20-regular",
        [PrinterActionIcons.Calibrate] = "fluent:gauge-20-regular",
        [PrinterActionIcons.Camera] = "fluent:camera-20-regular",
        [PrinterActionIcons.Macro] = "fluent:code-20-regular",
        [PrinterActionIcons.Alert] = "fluent:alert-20-regular",
    };

    /// <summary>The icon for an action's key.</summary>
    public static string For(string? key) =>
        key is not null && ByKey.TryGetValue(key, out var icon) ? icon : Generic;
}
