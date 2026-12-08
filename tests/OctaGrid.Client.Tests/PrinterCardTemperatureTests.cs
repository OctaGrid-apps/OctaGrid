using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using static OctaGrid.Client.Tests.PrinterPageTabsTests;

namespace OctaGrid.Client.Tests;

/// <summary>The temperatures the printer card shows, and which sensor each value came from.</summary>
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
        Temperatures = [t0 with { ToolId = "t0" }, t1 with { ToolId = "t1" }],
    };

    private static TemperatureSensor Nozzle(string id, double? current, double? target) =>
        new(id, TemperatureRole.Nozzle, current) { Target = target };

    private void Send(PrinterTelemetry telemetry) =>
        WeakReferenceMessenger.Default.Send(new PrinterTelemetryData(telemetry), _item.Id);

    [Fact]
    public void A_switch_to_another_nozzle_never_shows_the_previous_nozzle_values_as_its_own()
    {
        Send(Idex(_item.Id, "t0", Nozzle("n0", 215, 215), Nozzle("n1", null, 0)));

        Send(Idex(_item.Id, "t1", Nozzle("n0", 215, 215), Nozzle("n1", null, 0)));

        Assert.Null(_item.NozzleTemperature);
        Assert.Equal(0, _item.NozzleTargetTemperature);
    }

    [Fact]
    public void A_value_the_same_nozzle_did_not_report_keeps_its_last_one()
    {
        Send(Idex(_item.Id, "t0", Nozzle("n0", 215, 215), Nozzle("n1", 30, 0)));

        Send(Idex(_item.Id, "t0", Nozzle("n0", null, 220), Nozzle("n1", 30, 0)));

        Assert.Equal(215, _item.NozzleTemperature);
        Assert.Equal(220, _item.NozzleTargetTemperature);
    }

    [Fact]
    public void A_snapshot_without_temperatures_keeps_what_the_card_shows()
    {
        Send(Idex(_item.Id, "t0", Nozzle("n0", 215, 215), Nozzle("n1", 30, 0)));

        Send(new PrinterTelemetry(_item.Id) { State = UniversalPrinterState.Connecting });

        Assert.Equal(215, _item.NozzleTemperature);
        Assert.Equal(215, _item.NozzleTargetTemperature);
    }
}
