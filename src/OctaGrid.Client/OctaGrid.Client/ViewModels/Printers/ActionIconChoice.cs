using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>An icon the icon picker offers for an action.</summary>
/// <param name="Name">The Fluent icon name an action stores, such as <c>fire</c>.</param>
/// <param name="Label">What it is for, as its tooltip says.</param>
public sealed record ActionIconChoice(string Name, string Label)
{
    /// <summary>The icon as an Iconify key.</summary>
    public string Key => PrinterActionIconKeys.For(Name);

    public string Tooltip => $"{Label} ({Name})";

    /// <summary>Icons for common printer actions, five to a row: heat and power, motion, filament, the print, the rest.</summary>
    public static IReadOnlyList<ActionIconChoice> Common { get; } =
    [
        new(PrinterActionIcons.Light, "Light"),
        new("fire", "Heat"),
        new(PrinterActionIcons.Temperature, "Temperature"),
        new(PrinterActionIcons.Cool, "Cool"),
        new(PrinterActionIcons.Power, "Power"),
        new(PrinterActionIcons.Home, "Home"),
        new("arrow-move", "Move"),
        new("target", "Probe"),
        new("grid", "Bed mesh"),
        new("ruler", "Measure"),
        new(PrinterActionIcons.Filament, "Filament"),
        new("arrow-download", "Load"),
        new("arrow-upload", "Unload"),
        new(PrinterActionIcons.Cut, "Cut"),
        new(PrinterActionIcons.Clean, "Clean"),
        new("play", "Start"),
        new("pause", "Pause"),
        new("stop", "Stop"),
        new("arrow-reset", "Reset"),
        new("timer", "Timer"),
        new(PrinterActionIcons.Calibrate, "Calibrate"),
        new("wrench", "Maintenance"),
        new(PrinterActionIcons.Camera, "Camera"),
        new(PrinterActionIcons.Macro, "Macro"),
        new(PrinterActionIcons.Alert, "Alert"),
    ];
}
