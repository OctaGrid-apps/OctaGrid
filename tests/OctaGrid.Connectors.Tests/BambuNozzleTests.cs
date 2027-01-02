using System.Text.Json;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// The nozzles a Bambu printer reports. The reports are cut from messages recorded from an H2D while Bambu Studio heated
/// its left nozzle to 60 °C and its right one to 70 °C and switched between them, and from a single-nozzle P2S.
/// </summary>
public class BambuNozzleTests
{
    // The H2D after both targets were set, with the left nozzle (id 1) active. The top-level nozzle_temper follows the
    // right nozzle.
    private const string H2dHeating = """
        {
          "command": "push_status",
          "nozzle_temper": 28.0,
          "nozzle_target_temper": 70.0,
          "bed_temper": 26.0,
          "bed_target_temper": 0.0,
          "device": {
            "extruder": {
              "info": [
                { "id": 0, "temp": 4587548, "hnow": 0, "info": 9, "stat": 0 },
                { "id": 1, "temp": 3932193, "hnow": 1, "info": 30, "stat": 393984 }
              ],
              "state": 274
            },
            "nozzle": {
              "exist": 3,
              "info": [
                { "diameter": 0.4, "id": 0, "type": "HS01", "wear": 0 },
                { "diameter": 0.4, "id": 1, "type": "HS01", "wear": 0 }
              ],
              "state": 0
            }
          }
        }
        """;

    private static PrinterTelemetry Map(params string[] reports)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        foreach (var report in reports)
        {
            mapper.Apply(JsonElement.Parse(report));
        }

        return mapper.Snapshot();
    }

    private static string State(long state) => $$"""
        { "command": "push_status", "device": { "extruder": { "state": {{state}} } } }
        """;

    [Fact]
    public void An_H2D_reports_each_nozzle_as_a_tool_with_its_own_temperature_and_target()
    {
        var telemetry = Map(H2dHeating);

        Assert.Collection(
            telemetry.Tools,
            right =>
            {
                Assert.Equal(("extruder0", 0, "Right", false, 0.4), (right.Id, right.Index, right.Name, right.IsActive, right.NozzleDiameter));
            },
            left =>
            {
                Assert.Equal(("extruder1", 1, "Left", true, 0.4), (left.Id, left.Index, left.Name, left.IsActive, left.NozzleDiameter));
            });

        var nozzles = telemetry.Temperatures.Where(s => s.Role == TemperatureRole.Nozzle).ToList();
        Assert.Equal(
            [("extruder0", 28d, 70d, "extruder0"), ("extruder1", 33d, 60d, "extruder1")],
            nozzles.Select(s => (s.Id, s.Current!.Value, s.Target!.Value, s.ToolId)));
        Assert.DoesNotContain(telemetry.Temperatures, s => s.Id == TemperatureSensorIds.Nozzle);
        Assert.Contains(telemetry.Temperatures, s => s.Id == TemperatureSensorIds.Bed);
    }

    [Theory]
    // Switching to the right nozzle: 0x2012 while it starts, then 0x2002 and 2 once done.
    [InlineData(new long[] { 8210, 8194, 2 }, "extruder0")]
    // Switching back to the left one passes through 0x21F2, which names no extruder.
    [InlineData(new long[] { 2, 8450, 8690 }, "extruder0")]
    [InlineData(new long[] { 2, 8450, 8690, 8466, 274 }, "extruder1")]
    public void The_active_nozzle_follows_the_extruder_state(long[] states, string active)
    {
        var telemetry = Map([H2dHeating, .. states.Select(State)]);

        Assert.Equal(active, Assert.Single(telemetry.Tools, t => t.IsActive).Id);
    }

    [Theory]
    [InlineData(new long[] { 8210 }, false)]
    [InlineData(new long[] { 8210, 8194 }, false)]
    [InlineData(new long[] { 8210, 8194, 2 }, true)]
    [InlineData(new long[] { 2, 8450 }, false)]
    [InlineData(new long[] { 2, 8450, 8690 }, false)]
    [InlineData(new long[] { 2, 8450, 8690, 8466 }, false)]
    [InlineData(new long[] { 2, 8450, 8690, 8466, 274 }, true)]
    // Recorded while the left nozzle was active and no switch was under way.
    [InlineData(new long[] { 0x8112 }, true)]
    public void No_nozzle_can_extrude_until_a_switch_between_them_ends(long[] states, bool canExtrude)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(JsonElement.Parse(H2dHeating));
        mapper.Apply(JsonElement.Parse("""{ "cfg": "C01857DA90", "fun": "4023FF18FFF9CB7", "aux": "2000004", "stat": "1640208070" }"""));

        foreach (var state in states)
        {
            var before = mapper.Snapshot().Temperatures.Select(t => t.MinExtrudeTemperature).ToList();
            var changed = mapper.Apply(JsonElement.Parse(State(state)));
            Assert.True(changed || before.SequenceEqual(mapper.Snapshot().Temperatures.Select(t => t.MinExtrudeTemperature)));
        }

        int? expected = canExtrude ? 170 : null;
        Assert.Equal(
            [("extruder0", expected), ("extruder1", expected)],
            mapper.Snapshot().Temperatures.Where(t => t.Role == TemperatureRole.Nozzle).Select(t => (t.Id, t.MinExtrudeTemperature)));
    }

    [Fact]
    public void A_report_without_the_extruders_keeps_their_last_temperatures()
    {
        var telemetry = Map(H2dHeating, """{ "command": "push_status", "bed_temper": 27.0 }""");

        Assert.Equal([28d, 33d], telemetry.Temperatures.Where(s => s.Role == TemperatureRole.Nozzle).Select(s => s.Current!.Value));
    }

    [Fact]
    public void A_printer_with_one_nozzle_keeps_reporting_it_as_the_nozzle()
    {
        // From a P2S, which lists its one extruder too.
        var telemetry = Map("""
            {
              "command": "push_status",
              "nozzle_temper": 31.0,
              "nozzle_target_temper": 0.0,
              "device": {
                "extruder": { "info": [ { "id": 0, "temp": 31 } ], "state": 1 },
                "nozzle": { "info": [ { "diameter": 0.4, "id": 0 } ] }
              }
            }
            """);

        Assert.Empty(telemetry.Tools);
        var nozzle = Assert.Single(telemetry.Temperatures);
        Assert.Equal((TemperatureSensorIds.Nozzle, 31d), (nozzle.Id, nozzle.Current!.Value));
    }
}
