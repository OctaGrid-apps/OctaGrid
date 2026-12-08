using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Messaging;
using static OctaGrid.Client.Tests.TemperatureHistoryTests;

namespace OctaGrid.Client.Tests;

public class TemperatureChartViewModelTests
{
    private const string Mcu = "temperature_sensor STM32_MCU";
    private const string Host = "temperature_sensor CB1_Host";
    private const string Driver = "tmc2240 stepper_x";

    // What the Moonraker connector reports for a one-tool Klipper printer with board, host and driver sensors.
    private static readonly PrinterTelemetry Klipper = new(Guid.NewGuid())
    {
        Temperatures =
        [
            new TemperatureSensor(TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, 24.6) { Target = 0 },
            new TemperatureSensor(TemperatureSensorIds.Bed, TemperatureRole.Bed, 22.5) { Target = 0 },
            new TemperatureSensor(Mcu, TemperatureRole.Board, 52.7) { Name = "STM32_MCU" },
            new TemperatureSensor(Host, TemperatureRole.Host, 50.8) { Name = "CB1_Host" },
            new TemperatureSensor(Driver, TemperatureRole.Driver, null) { Name = "stepper_x" },
        ],
    };

    private static TemperatureChartViewModel Chart(InMemorySettingsStore? settings = null, PrinterTelemetry? telemetry = null) =>
        new(new TemperatureHistory(), settings ?? new InMemorySettingsStore(), ChartSensor.From(telemetry ?? Klipper));

    private static TemperatureSeriesViewModel Series(TemperatureChartViewModel chart, string key) =>
        chart.Series.Single(s => s.Key == key);

    [Fact]
    public void The_legend_lists_every_sensor_by_its_short_name_and_draws_only_the_hotend_and_bed()
    {
        var chart = Chart();

        Assert.Equal(["Hotend", "Bed", "STM32_MCU", "CB1_Host", "stepper_x"], chart.Series.Select(s => s.Label));
        Assert.Equal([TemperatureSensorIds.Nozzle, TemperatureSensorIds.Bed], chart.Lines.Select(l => l.Key));
    }

    [Fact]
    public void Every_nozzle_of_a_printer_with_several_tools_is_drawn_and_named_after_its_tool()
    {
        var telemetry = new PrinterTelemetry(Guid.NewGuid())
        {
            Tools = [new PrinterTool("extruder1", 1), new PrinterTool("extruder", 0) { IsActive = true }],
            Temperatures =
            [
                new TemperatureSensor(TemperatureSensorIds.Bed, TemperatureRole.Bed, 60),
                new TemperatureSensor("extruder1", TemperatureRole.Nozzle, 150) { ToolId = "extruder1" },
                new TemperatureSensor("extruder", TemperatureRole.Nozzle, 215) { ToolId = "extruder" },
            ],
        };

        var chart = Chart(telemetry: telemetry);

        Assert.Equal(["Hotend T0", "Hotend T1", "Bed"], chart.Lines.Select(l => l.Label));
    }

    [Fact]
    public void Turning_on_a_sensor_draws_it_and_is_remembered_without_losing_other_choices()
    {
        var settings = new InMemorySettingsStore(new ClientSettings { ShownChartSeries = ["temperature_sensor chamber"] });
        var chart = Chart(settings);

        Series(chart, Mcu).IsVisible = true;

        Assert.Equal([TemperatureSensorIds.Nozzle, TemperatureSensorIds.Bed, Mcu], chart.Lines.Select(l => l.Key));
        Assert.Equal([Mcu, "temperature_sensor chamber"], settings.ClientSettings.ShownChartSeries);
        Assert.Empty(settings.ClientSettings.HiddenChartSeries);

        Series(chart, Mcu).IsVisible = false;

        Assert.Equal(["temperature_sensor chamber"], settings.ClientSettings.ShownChartSeries);
        Assert.DoesNotContain(Mcu, chart.Lines.Select(l => l.Key));
    }

    [Fact]
    public void Hiding_the_bed_is_remembered_as_hidden()
    {
        var settings = new InMemorySettingsStore(new ClientSettings { HiddenChartSeries = ["extruder1"] });
        var chart = Chart(settings);

        Series(chart, TemperatureSensorIds.Bed).IsVisible = false;

        Assert.Equal([TemperatureSensorIds.Nozzle], chart.Lines.Select(l => l.Key));
        Assert.Equal([TemperatureSensorIds.Bed, "extruder1"], settings.ClientSettings.HiddenChartSeries);
        Assert.Empty(settings.ClientSettings.ShownChartSeries);
    }

    [Fact]
    public void Choices_made_before_are_restored()
    {
        var settings = new InMemorySettingsStore(new ClientSettings { HiddenChartSeries = [TemperatureSensorIds.Bed], ShownChartSeries = [Host] });

        var chart = Chart(settings);

        Assert.Equal([TemperatureSensorIds.Nozzle, Host], chart.Lines.Select(l => l.Key));
    }

    [Fact]
    public void Every_other_sensor_has_its_own_colour_and_keeps_it_when_another_is_turned_on()
    {
        var chart = Chart();
        var colours = chart.Series.Skip(2).Select(s => s.Line.Colour).ToList();

        Series(chart, Host).IsVisible = true;
        Series(chart, Mcu).IsVisible = true;

        Assert.Equal(colours.Count, colours.Distinct().Count());
        Assert.Equal(colours, chart.Series.Skip(2).Select(s => s.Line.Colour));
        Assert.Equal(Series(chart, Host).Line, chart.Lines.Single(l => l.Key == Host));
    }

    [Fact]
    public void A_reading_only_the_history_has_is_listed_and_drawn_only_when_it_is_the_hotend_or_bed()
    {
        var history = new TemperatureHistory();
        history.Add(Sample(0, 200, bed: 60));
        history.Add(new TelemetrySample(Sample(1, 0).Time, [new TelemetryReading("chamber", 30, null)]));

        var chart = new TemperatureChartViewModel(history, new InMemorySettingsStore());

        Assert.Equal(["Hotend", "Bed", "chamber"], chart.Series.Select(s => s.Label));
        Assert.Equal([TemperatureSensorIds.Nozzle, TemperatureSensorIds.Bed], chart.Lines.Select(l => l.Key));
    }

    [Fact]
    public void Sensors_reported_again_unchanged_leave_the_legend_as_it_is()
    {
        var chart = Chart();
        var before = chart.Series.ToList();

        chart.Describe(ChartSensor.From(Klipper with { }));

        Assert.Equal(before, chart.Series);
    }

    [Fact]
    public void A_sensor_the_printer_starts_reporting_joins_the_legend_without_being_drawn()
    {
        var chart = new TemperatureChartViewModel(new TemperatureHistory(), new InMemorySettingsStore());

        chart.Describe(ChartSensor.From(Klipper));

        Assert.Equal(5, chart.Series.Count);
        Assert.False(Series(chart, Driver).IsVisible);
        Assert.Equal([TemperatureSensorIds.Nozzle, TemperatureSensorIds.Bed], chart.Lines.Select(l => l.Key));
    }
}
