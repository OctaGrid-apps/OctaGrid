using OctaGrid.Client.Models;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Tests;

public class MainTemperaturesTests
{
    private static readonly Guid Printer = Guid.NewGuid();

    [Fact]
    public void A_printer_with_one_tool_shows_its_hotend_and_bed_and_nothing_else()
    {
        var telemetry = new PrinterTelemetry(Printer)
        {
            Temperatures =
            [
                new TemperatureSensor("temperature_sensor mcu_temp", TemperatureRole.Board, 40) { Name = "mcu_temp" },
                new TemperatureSensor(TemperatureSensorIds.Bed, TemperatureRole.Bed, 60),
                new TemperatureSensor(TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, 210),
            ]
        };

        Assert.Equal(
            [(TemperatureSensorIds.Nozzle, "Hotend", false), (TemperatureSensorIds.Bed, "Bed", false)],
            MainTemperatures.Of(telemetry).Select(t => (t.Sensor.Id, t.Label, t.IsActive)));
    }

    [Fact]
    public void Every_nozzle_is_shown_in_tool_order_named_after_its_tool_with_the_printing_ones_marked()
    {
        var telemetry = new PrinterTelemetry(Printer)
        {
            Tools = [new PrinterTool("t2", 2), new PrinterTool("t0", 0) { IsActive = true }, new PrinterTool("t1", 1) { IsActive = true }],
            Temperatures =
            [
                new TemperatureSensor(TemperatureSensorIds.Bed, TemperatureRole.Bed, 60),
                new TemperatureSensor("n2", TemperatureRole.Nozzle, 30) { ToolId = "t2" },
                new TemperatureSensor("n0", TemperatureRole.Nozzle, 215) { ToolId = "t0" },
                new TemperatureSensor("n1", TemperatureRole.Nozzle, 215) { ToolId = "t1" },
            ]
        };

        Assert.Equal(
            [("n0", "Hotend T0", true), ("n1", "Hotend T1", true), ("n2", "Hotend T2", false), (TemperatureSensorIds.Bed, "Bed", false)],
            MainTemperatures.Of(telemetry).Select(t => (t.Sensor.Id, t.Label, t.IsActive)));
    }

    [Fact]
    public void A_printer_without_nozzle_or_bed_shows_neither()
    {
        var telemetry = new PrinterTelemetry(Printer) { Temperatures = [new TemperatureSensor("chamber", TemperatureRole.Chamber, 30)] };

        Assert.Empty(MainTemperatures.Of(telemetry));
    }
}
