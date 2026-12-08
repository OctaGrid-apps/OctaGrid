using OctaGrid.Client.Models;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Tests;

public class MainTemperaturesTests
{
    private static readonly Guid Printer = Guid.NewGuid();

    private static PrinterTelemetry TwoHeads(bool t0Active, double t0Target, bool t1Active, double t1Target) => new(Printer)
    {
        Tools = [new PrinterTool("t0", 0) { IsActive = t0Active }, new PrinterTool("t1", 1) { IsActive = t1Active }],
        Temperatures =
        [
            new TemperatureSensor("n0", TemperatureRole.Nozzle, 200) { Target = t0Target, ToolId = "t0" },
            new TemperatureSensor("n1", TemperatureRole.Nozzle, 30) { Target = t1Target, ToolId = "t1" },
        ]
    };

    [Theory]
    [InlineData(0)]
    [InlineData(210)]
    public void A_printer_with_one_tool_shows_its_nozzle_and_bed_whether_or_not_it_heats(double target)
    {
        var telemetry = new PrinterTelemetry(Printer)
        {
            Temperatures =
            [
                new TemperatureSensor("temperature_sensor mcu_temp", TemperatureRole.Board, 40),
                new TemperatureSensor(TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, 210) { Target = target },
                new TemperatureSensor(TemperatureSensorIds.Bed, TemperatureRole.Bed, 60),
            ]
        };

        Assert.Equal([TemperatureSensorIds.Nozzle], MainTemperatures.Nozzles(telemetry).Select(s => s.Id));
        Assert.Equal(60, MainTemperatures.Bed(telemetry)?.Current);
    }

    [Theory]
    [InlineData(true, 0, false, 0, new[] { "n0" })]      // one head printing
    [InlineData(true, 210, true, 210, new[] { "n0", "n1" })]  // IDEX copy or mirror mode
    [InlineData(false, 0, true, 0, new[] { "n1" })]      // toolchanger after a change
    [InlineData(false, 210, true, 0, new[] { "n1", "n0" })]   // the next head preheats: the printing one comes first
    [InlineData(false, 0, false, 0, new[] { "n0" })]     // idle: the first nozzle, so the card is not empty
    public void A_printer_with_several_heads_shows_the_nozzles_that_print_or_heat(
        bool t0Active, double t0Target, bool t1Active, double t1Target, string[] expected)
    {
        var nozzles = MainTemperatures.Nozzles(TwoHeads(t0Active, t0Target, t1Active, t1Target));

        Assert.Equal(expected, nozzles.Select(s => s.Id));
    }

    [Fact]
    public void A_printer_without_nozzle_or_bed_shows_neither()
    {
        var telemetry = new PrinterTelemetry(Printer) { Temperatures = [new TemperatureSensor("chamber", TemperatureRole.Chamber, 30)] };

        Assert.Empty(MainTemperatures.Nozzles(telemetry));
        Assert.Null(MainTemperatures.Bed(telemetry));
    }
}
