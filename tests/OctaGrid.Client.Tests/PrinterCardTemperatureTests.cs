using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using static OctaGrid.Client.Tests.PrinterPageTabsTests;

namespace OctaGrid.Client.Tests;

/// <summary>The temperature tiles the printer card shows, and which sensor each value came from.</summary>
public class PrinterCardTemperatureTests
{
    private readonly PrinterStatusWidget _item = new() { Id = Guid.NewGuid(), Name = "IDEX", State = UniversalPrinterState.Idle };
    private readonly PrinterDashboardCardViewModel _card;

    public PrinterCardTemperatureTests()
    {
        _card = new PrinterDashboardCardViewModel(_item, new FakeCommands(), new ByteArrayImageCache());
    }

    private static PrinterTelemetry Idex(Guid printerId, string activeTool, TemperatureSensor t0, TemperatureSensor t1) => new(printerId)
    {
        State = UniversalPrinterState.Printing,
        Tools = [new PrinterTool("t0", 0) { IsActive = activeTool == "t0" }, new PrinterTool("t1", 1) { IsActive = activeTool == "t1" }],
        Temperatures =
        [
            t0 with { ToolId = "t0" },
            t1 with { ToolId = "t1" },
            new TemperatureSensor(TemperatureSensorIds.Bed, TemperatureRole.Bed, 60) { Target = 60 },
        ],
    };

    private static TemperatureSensor Nozzle(string id, double? current, double? target) =>
        new(id, TemperatureRole.Nozzle, current) { Target = target };

    private void Send(PrinterTelemetry telemetry) =>
        WeakReferenceMessenger.Default.Send(new PrinterTelemetryData(telemetry), _item.Id);

    private IEnumerable<(string, string, double?, double?, bool)> Tiles() =>
        _item.Temperatures.Select(t => (t.SensorId, t.Label, t.Current, t.Target, t.IsActive));

    [Fact]
    public void A_printer_that_has_not_reported_shows_an_empty_hotend_and_bed()
    {
        Assert.Equal(
            [(TemperatureSensorIds.Nozzle, "Hotend", null, null, false), (TemperatureSensorIds.Bed, "Bed", null, null, false)],
            Tiles());
    }

    [Fact]
    public void Every_nozzle_has_a_tile_of_its_own_that_keeps_its_values_when_another_tool_becomes_active()
    {
        Send(Idex(_item.Id, "t0", Nozzle("n0", 215, 215), Nozzle("n1", null, 0)));
        var tiles = _item.Temperatures.ToList();

        Send(Idex(_item.Id, "t1", Nozzle("n0", 215, 215), Nozzle("n1", null, 0)));

        Assert.Equal(
            [("n0", "Hotend T0", 215, 215, false), ("n1", "Hotend T1", null, 0, true), (TemperatureSensorIds.Bed, "Bed", 60, 60, false)],
            Tiles());
        Assert.Equal(tiles, _item.Temperatures);
    }

    [Fact]
    public void A_value_the_same_nozzle_did_not_report_keeps_its_last_one()
    {
        Send(Idex(_item.Id, "t0", Nozzle("n0", 215, 215), Nozzle("n1", 30, 0)));

        Send(Idex(_item.Id, "t0", Nozzle("n0", null, 220), Nozzle("n1", 30, 0)));

        Assert.Equal((215, 220), (_item.Temperatures[0].Current, _item.Temperatures[0].Target));
    }

    [Fact]
    public void A_snapshot_without_temperatures_keeps_what_the_card_shows()
    {
        Send(Idex(_item.Id, "t0", Nozzle("n0", 215, 215), Nozzle("n1", 30, 0)));

        Send(new PrinterTelemetry(_item.Id) { State = UniversalPrinterState.Connecting });

        Assert.Equal(["n0", "n1", TemperatureSensorIds.Bed], _item.Temperatures.Select(t => t.SensorId));
        Assert.Equal(215, _item.Temperatures[0].Current);
    }

    [Fact]
    public void A_nozzle_the_printer_no_longer_reports_loses_its_tile()
    {
        Send(Idex(_item.Id, "t0", Nozzle("n0", 215, 215), Nozzle("n1", 30, 0)));

        Send(new PrinterTelemetry(_item.Id)
        {
            Temperatures =
            [
                new TemperatureSensor(TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, 210),
                new TemperatureSensor(TemperatureSensorIds.Bed, TemperatureRole.Bed, 60),
            ],
        });

        Assert.Equal([TemperatureSensorIds.Nozzle, TemperatureSensorIds.Bed], _item.Temperatures.Select(t => t.SensorId));
    }

    [Fact]
    public void A_screen_reader_hears_which_tile_it_is_and_whether_that_head_is_the_active_tool()
    {
        Send(Idex(_item.Id, "t1", Nozzle("n0", 30, 0), Nozzle("n1", 215.04, 215)));

        Assert.Contains("Hotend T1, active tool", _item.Temperatures[1].AccessibleName);
        Assert.DoesNotContain("active", _item.Temperatures[0].AccessibleName);
    }

    // Klipper always has a current extruder, and the connector marks its tool active whatever the printer does.
    [Fact]
    public void The_active_tool_of_an_idle_printer_is_not_said_to_be_printing()
    {
        Send(Idex(_item.Id, "t0", Nozzle("extruder", 25, 0), Nozzle("extruder1", 25, 0)) with { State = UniversalPrinterState.Idle });

        Assert.True(_item.Temperatures[0].IsActive);
        Assert.StartsWith("Hotend T0, active tool:", _item.Temperatures[0].AccessibleName);
        Assert.DoesNotContain("printing", _item.Temperatures[0].AccessibleName);
    }
}
