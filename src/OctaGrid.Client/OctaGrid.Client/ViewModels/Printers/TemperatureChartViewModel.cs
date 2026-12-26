using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>One line of the temperature chart, as its legend shows it: a toggle that hides or shows the line.</summary>
public partial class TemperatureSeriesViewModel : ViewModelBase
{
    public TemperatureSeriesViewModel(ChartSensor sensor, int colour, bool isVisible)
    {
        Sensor = sensor;
        Line = new ChartLine(sensor.Key, sensor.Label, colour);
        IsVisible = isVisible;
    }

    public ChartSensor Sensor { get; }

    /// <summary>The line as the chart draws it; also gives the legend its colour.</summary>
    public ChartLine Line { get; }

    public string Key => Sensor.Key;

    public string Label => Sensor.Label;

    [ObservableProperty]
    public partial bool IsVisible { get; set; }
}

/// <summary>
/// The temperature chart on the printer page with its legend. The nozzles and the bed are drawn unless the user hid them,
/// any other sensor only once the user turned it on. Both choices are kept in the client settings for every printer and
/// restored the next time a chart is shown.
/// </summary>
public partial class TemperatureChartViewModel : ViewModelBase
{
    private readonly ILogger<TemperatureChartViewModel> _logger;
    private readonly IAppSettingsStore _settings;
    private IReadOnlyList<ChartSensor>? _sensors;

    public TemperatureChartViewModel(
        TemperatureHistory history,
        IAppSettingsStore settings,
        IReadOnlyList<ChartSensor>? sensors = null,
        ILogger<TemperatureChartViewModel>? logger = null)
    {
        History = history;
        _settings = settings;
        _logger = logger ?? NullLogger<TemperatureChartViewModel>.Instance;
        Describe(sensors ?? []);
    }

    /// <summary>The readings the chart draws.</summary>
    public TemperatureHistory History { get; }

    /// <summary>
    /// The legend: the sensors the printer reports, then any other reading the history has. It is rebuilt when the
    /// printer reports other sensors.
    /// </summary>
    public ObservableCollection<TemperatureSeriesViewModel> Series { get; } = [];

    /// <summary>The lines the chart draws, in legend order. A new list on every change, so the chart redraws.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ChartLine> Lines { get; private set; } = [];

    /// <summary>Takes the printer's sensors, as <see cref="ChartSensor.From" /> lists them. Nothing happens when they did not change.</summary>
    public void Describe(IReadOnlyList<ChartSensor> sensors)
    {
        if (_sensors is not null && sensors.SequenceEqual(_sensors))
        {
            return;
        }

        _sensors = sensors;
        Rebuild(sensors);
    }

    /// <summary>Lists the sensors of history that arrived after the chart was opened.</summary>
    internal void DescribeHistory() => Rebuild(_sensors ?? []);

    private void Rebuild(IReadOnlyList<ChartSensor> sensors)
    {
        var described = sensors.Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        var others = History.Snapshot()
            .SelectMany(s => s.Readings)
            .Select(r => r.Key)
            .Distinct(StringComparer.Ordinal)
            .Where(key => !described.Contains(key))
            .Select(ChartSensor.ForKey)
            .OrderBy(s => s.ShownByDefault ? 0 : 1);

        foreach (var series in Series)
        {
            series.PropertyChanged -= OnSeriesChanged;
        }

        Series.Clear();
        var hidden = _settings.ClientSettings.HiddenChartSeries.ToHashSet(StringComparer.Ordinal);
        var shown = _settings.ClientSettings.ShownChartSeries.ToHashSet(StringComparer.Ordinal);
        var colour = 0;
        foreach (var sensor in sensors.Concat(others))
        {
            // The hotend and bed of a one-tool printer have colours of their own in the theme; the palette is for the rest.
            var ownColour = sensor.Key is TemperatureSensorIds.Nozzle or TemperatureSensorIds.Bed;
            var isVisible = sensor.ShownByDefault ? !hidden.Contains(sensor.Key) : shown.Contains(sensor.Key);
            var series = new TemperatureSeriesViewModel(sensor, ownColour ? 0 : colour++, isVisible);
            series.PropertyChanged += OnSeriesChanged;
            Series.Add(series);
        }

        Lines = VisibleLines();
    }

    private List<ChartLine> VisibleLines() => Series.Where(s => s.IsVisible).Select(s => s.Line).ToList();

    private void OnSeriesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TemperatureSeriesViewModel.IsVisible) || sender is not TemperatureSeriesViewModel series)
        {
            return;
        }

        Lines = VisibleLines();

        // Only this key changes, so the choices made for other printers' sensors stay as the user left them.
        var key = series.Key;
        var visible = series.IsVisible;
        _settings.StartUpdate(
            s => series.Sensor.ShownByDefault
                ? s with { HiddenChartSeries = Toggled(s.HiddenChartSeries, key, include: !visible) }
                : s with { ShownChartSeries = Toggled(s.ShownChartSeries, key, include: visible) },
            _logger);
    }

    private static List<string> Toggled(IReadOnlyList<string> keys, string key, bool include) =>
        keys.Where(k => k != key).Concat(include ? [key] : []).Order(StringComparer.Ordinal).ToList();
}
