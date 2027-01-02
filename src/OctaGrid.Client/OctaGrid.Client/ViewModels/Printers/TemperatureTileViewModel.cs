using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OctaGrid.Client.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>One temperature on the card or the printer page: a nozzle or the bed. It only ever shows its own sensor.</summary>
public partial class TemperatureTileViewModel : ViewModelBase
{
    public TemperatureTileViewModel(string sensorId, string label)
    {
        SensorId = sensorId;
        Label = label;
    }

    public string SensorId { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(SetLabel), nameof(AccessibleName))]
    public partial string Label { get; private set; }

    /// <summary>The label as the tile's heading shows it.</summary>
    public string Title => Label.ToUpper(CultureInfo.CurrentCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial double? Current { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial double? Target { get; private set; }

    /// <summary>The highest target the user may set; null when the heater cannot be set.</summary>
    [ObservableProperty]
    public partial int? MaxTarget { get; private set; }

    /// <summary>True for the nozzle of an active tool: one that prints, or prints next while the printer is idle.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SetLabel), nameof(AccessibleName))]
    public partial bool IsActive { get; private set; }

    /// <summary>The name and tooltip of the button that sets the target. It covers the mark of the active tool, so it names it.</summary>
    public string SetLabel => $"Set the {Label} temperature{(IsActive ? " (active tool)" : string.Empty)}";

    /// <summary>What a screen reader says for the tile.</summary>
    public string AccessibleName =>
        string.Create(CultureInfo.CurrentCulture, $"{Label}{(IsActive ? ", active tool" : string.Empty)}: {Shown(Current)}, target {Shown(Target)}");

    /// <summary>
    /// Takes the sensor's latest values. A value it did not report keeps the last one, so a printer that sends only what
    /// changed does not blank the tile.
    /// </summary>
    public void Show(MainTemperature temperature)
    {
        Label = temperature.Label;
        IsActive = temperature.IsActive;
        MaxTarget = temperature.Sensor.MaxTarget;
        if (temperature.Sensor.Current is { } current)
        {
            Current = current;
        }

        if (temperature.Sensor.Target is { } target)
        {
            Target = target;
        }
    }

    private static string Shown(double? value) => value is { } v ? v.ToString("0.0°", CultureInfo.CurrentCulture) : "unknown";
}
