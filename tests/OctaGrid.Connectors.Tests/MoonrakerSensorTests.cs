using System.Text.Json;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// A Klipper printer reports every heater and temperature sensor it has, found from its own objects. Payloads were
/// recorded from a Voron (Klipper v0.14) with an EBB CAN toolhead board, a Cartographer probe and a cabinet sensor; the
/// configfile answer is cut down to the sections that name a sensor.
/// </summary>
public class MoonrakerSensorTests
{
    private const string Discovery = """
        {"eventtime":2199.886753548,"status":{
          "heaters":{"available_heaters":["heater_bed","extruder"],
            "available_sensors":["temperature_sensor cartographer_coil","temperature_sensor cartographer","temperature_sensor EBBCan_NTC","temperature_sensor STM32_MCU","temperature_sensor CB1_Host","heater_bed","temperature_sensor Cabinet_T_&_RH","extruder"],
            "available_monitors":["tmc2240 stepper_x","tmc2240 stepper_y"]},
          "configfile":{"settings":{
            "temperature_sensor cartographer":{"sensor_type":"temperature_mcu"},
            "temperature_sensor ebbcan_ntc":{"sensor_type":"Generic 3950"},
            "extruder":{"sensor_type":"ATC Semitec 104NT-4-R025H42G","nozzle_diameter":0.4},
            "temperature_sensor stm32_mcu":{"sensor_type":"temperature_mcu"},
            "temperature_sensor cb1_host":{"sensor_type":"temperature_host"},
            "tmc2240 stepper_x":{},"tmc2240 stepper_y":{},
            "heater_bed":{"sensor_type":"Generic 3950"},
            "temperature_sensor cabinet_t_&_rh":{"sensor_type":"AHT3X"}}}}}
        """;

    private const string Status = """
        {"eventtime":2200.137677257,"status":{
          "extruder":{"temperature":24.57,"target":0.0,"power":0.0,"can_extrude":false,"pressure_advance":0.05,"smooth_time":0.04,"motion_queue":null},
          "heater_bed":{"temperature":22.49,"target":0.0,"power":0.0},
          "temperature_sensor cartographer_coil":{"temperature":24.65,"measured_min_temp":23.86,"measured_max_temp":24.76},
          "temperature_sensor cartographer":{"temperature":28.7,"measured_min_temp":26.73,"measured_max_temp":28.86},
          "temperature_sensor EBBCan_NTC":{"temperature":34.21,"measured_min_temp":32.07,"measured_max_temp":34.41},
          "temperature_sensor STM32_MCU":{"temperature":52.7,"measured_min_temp":49.44,"measured_max_temp":52.94},
          "temperature_sensor CB1_Host":{"temperature":50.77,"measured_min_temp":48.91,"measured_max_temp":52.39},
          "temperature_sensor Cabinet_T_&_RH":{"temperature":21.74,"measured_min_temp":21.41,"measured_max_temp":21.74},
          "tmc2240 stepper_x":{"mcu_phase_offset":127,"phase_offset_position":0.39687500000000003,"run_current":1.0993300738759606,"hold_current":1.0993300738759606,"drv_status":null,"temperature":null}}}
        """;

    // The recorded configfile answer was cut down before it held a max_temp, which Klipper lists for every heater: these
    // values are the test's own, put into the recorded sections.
    internal static JsonElement DiscoveryWithLimits(string extruderMax) => JsonElement.Parse(Discovery
        .Replace("\"nozzle_diameter\":0.4", $"\"nozzle_diameter\":0.4,\"max_temp\":{extruderMax}", StringComparison.Ordinal)
        .Replace("\"heater_bed\":{", "\"heater_bed\":{\"max_temp\":120.0,", StringComparison.Ordinal)
        .Replace("\"temperature_sensor cartographer\":{", "\"temperature_sensor cartographer\":{\"max_temp\":105.0,", StringComparison.Ordinal));

    [Theory]
    [InlineData("300.0", 300)]
    [InlineData("275.9", 275)]
    [InlineData("700.0", 500)]
    [InlineData("null", null)]
    public void Only_the_extruder_and_bed_can_be_set_up_to_their_configured_maximum(string extruderMax, int? expected)
    {
        var sink = new RecordingSink();
        var listener = new MoonrakerListener(Guid.NewGuid(), sink);
        listener.UseSensors(KlipperSensors.Discover(DiscoveryWithLimits(extruderMax)));

        listener.OnStatusQueried(Json(Status));

        var limits = Assert.Single(sink.Sent).Temperatures.ToDictionary(t => t.Id, t => t.MaxTarget);
        Assert.Equal(expected, limits["nozzle"]);
        Assert.Equal(120, limits["bed"]);
        Assert.All(limits.Where(l => l.Key is not ("nozzle" or "bed")), l => Assert.Null(l.Value));
    }

    [Theory]
    [InlineData("170.0", 170)]
    [InlineData("170.2", 171)]
    [InlineData("0.0", 0)]
    [InlineData("-5", null)]
    [InlineData("null", null)]
    public void The_extruder_reports_its_configured_lowest_extrusion_temperature(string configured, int? expected)
    {
        var sink = new RecordingSink();
        var listener = new MoonrakerListener(Guid.NewGuid(), sink);

        // The recorded configuration has no min_extrude_temp, so the test adds it.
        listener.UseSensors(KlipperSensors.Discover(JsonElement.Parse(
            Discovery.Replace("\"nozzle_diameter\":0.4", $"\"nozzle_diameter\":0.4,\"min_extrude_temp\":{configured}", StringComparison.Ordinal))));
        listener.OnStatusQueried(Json(Status));

        var lowest = Assert.Single(sink.Sent).Temperatures.ToDictionary(t => t.Id, t => t.MinExtrudeTemperature);
        Assert.Equal(expected, lowest["nozzle"]);
        Assert.All(lowest.Where(l => l.Key != "nozzle"), l => Assert.Null(l.Value));
    }

    [Fact]
    public void Without_limits_no_heater_can_be_set()
    {
        Assert.All(KlipperSensors.Default.Sensors, s => Assert.Null(s.MaxTarget));
        Assert.All(KlipperSensors.Discover(Json(Discovery)).Sensors, s => Assert.Null(s.MaxTarget));
    }

    private sealed class RecordingSink : ITelemetrySink
    {
        public List<PrinterTelemetry> Sent { get; } = [];

        public void Send(PrinterTelemetry telemetry) => Sent.Add(telemetry);
    }

    private static JsonElement Json(string json) => JsonElement.Parse(json);

    private static (MoonrakerListener Listener, RecordingSink Sink) Subscribed()
    {
        var sink = new RecordingSink();
        var listener = new MoonrakerListener(Guid.NewGuid(), sink);
        listener.UseSensors(KlipperSensors.Discover(Json(Discovery)));
        listener.OnStatusQueried(Json(Status));
        return (listener, sink);
    }

    [Fact]
    public void Every_heater_sensor_and_driver_is_found_with_its_role()
    {
        var sensors = KlipperSensors.Discover(Json(Discovery));

        Assert.Equal(
            [
                ("extruder", "nozzle", TemperatureRole.Nozzle, null),
                ("heater_bed", "bed", TemperatureRole.Bed, null),
                ("temperature_sensor cartographer_coil", "temperature_sensor cartographer_coil", TemperatureRole.Other, "cartographer_coil"),
                ("temperature_sensor cartographer", "temperature_sensor cartographer", TemperatureRole.Board, "cartographer"),
                ("temperature_sensor EBBCan_NTC", "temperature_sensor EBBCan_NTC", TemperatureRole.Other, "EBBCan_NTC"),
                ("temperature_sensor STM32_MCU", "temperature_sensor STM32_MCU", TemperatureRole.Board, "STM32_MCU"),
                ("temperature_sensor CB1_Host", "temperature_sensor CB1_Host", TemperatureRole.Host, "CB1_Host"),
                ("temperature_sensor Cabinet_T_&_RH", "temperature_sensor Cabinet_T_&_RH", TemperatureRole.Chamber, "Cabinet_T_&_RH"),
                ("tmc2240 stepper_x", "tmc2240 stepper_x", TemperatureRole.Driver, "stepper_x"),
                ("tmc2240 stepper_y", "tmc2240 stepper_y", TemperatureRole.Driver, "stepper_y"),
            ],
            sensors.Sensors.Select(s => (s.ObjectName, s.Id, s.Role, s.Name)));
        Assert.Empty(sensors.Tools);
    }

    [Fact]
    public void The_subscription_asks_for_every_sensor_and_the_print_status()
    {
        var sensors = KlipperSensors.Discover(Json(Discovery));

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(sensors.SubscribeParams(MoonrakerClient.StatusObjects)));
        var objects = document.RootElement.GetProperty("objects").EnumerateObject().Select(o => o.Name).ToList();

        Assert.Equal(
            sensors.Sensors.Select(s => s.ObjectName).Concat(MoonrakerClient.StatusObjects.Keys).Order(),
            objects.Order());
    }

    [Fact]
    public void The_status_is_sent_with_every_sensor_and_a_driver_without_a_reading_as_unknown()
    {
        var (_, sink) = Subscribed();

        var sent = Assert.Single(sink.Sent);
        Assert.Empty(sent.Tools);
        Assert.Equal(
            [
                ("nozzle", 24.6, 0.0), ("bed", 22.5, 0.0),
                ("temperature_sensor cartographer_coil", 24.6, null), ("temperature_sensor cartographer", 28.7, null),
                ("temperature_sensor EBBCan_NTC", 34.2, null), ("temperature_sensor STM32_MCU", 52.7, null),
                ("temperature_sensor CB1_Host", 50.8, null), ("temperature_sensor Cabinet_T_&_RH", 21.7, null),
                ("tmc2240 stepper_x", (double?)null, (double?)null),
            ],
            sent.Temperatures.Select(t => (t.Id, t.Current, t.Target)));
    }

    [Fact]
    public void A_driver_that_stops_reporting_its_temperature_is_no_longer_shown_with_the_old_one()
    {
        var (listener, sink) = Subscribed();

        listener.OnStatusUpdate(Json("""{"tmc2240 stepper_x":{"temperature":41.0}}"""), 1);
        listener.OnStatusUpdate(Json("""{"tmc2240 stepper_x":{"temperature":null}}"""), 2);

        Assert.Equal(41.0, sink.Sent[1].Temperatures.Single(t => t.Id == "tmc2240 stepper_x").Current);
        Assert.Null(sink.Sent[2].Temperatures.Single(t => t.Id == "tmc2240 stepper_x").Current);
    }

    [Fact]
    public void A_sensor_left_out_of_a_new_discovery_is_no_longer_sent()
    {
        var (listener, sink) = Subscribed();

        listener.UseSensors(KlipperSensors.Default);
        listener.OnStatusQueried(Json(Status));

        Assert.Equal(["nozzle", "bed"], sink.Sent[^1].Temperatures.Select(t => t.Id));
    }

    [Theory]
    [InlineData("""{"eventtime":1.0,"status":{}}""")]
    [InlineData("""{"eventtime":1.0,"status":{"heaters":null}}""")]
    [InlineData("\"unexpected\"")]
    public void A_printer_that_cannot_list_its_sensors_reports_the_nozzle_and_bed(string answer)
    {
        Assert.Same(KlipperSensors.Default, KlipperSensors.Discover(Json(answer)));
    }
}
