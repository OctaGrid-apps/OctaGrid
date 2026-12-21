using System.Text.Json;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Testing;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// The chamber light toggle of Bambu printers. The reports and answers are cut from messages recorded from an X1C, a
/// P2S, an H2S and an H2D while Bambu Studio switched the light.
/// </summary>
public class BambuActionsTests
{
    private const string X1cLightOff = """
        { "command": "push_status", "lights_report": [ { "mode": "off", "node": "chamber_light" }, { "mode": "flashing", "node": "work_light" } ] }
        """;

    private const string X1cLightOn = """
        { "command": "push_status", "lights_report": [ { "mode": "on", "node": "chamber_light" }, { "mode": "flashing", "node": "work_light" } ] }
        """;

    private const string H2LightsOn = """
        {
          "command": "push_status",
          "lights_report": [
            { "mode": "on", "node": "chamber_light" },
            { "mode": "flashing", "node": "work_light" },
            { "mode": "on", "node": "chamber_light2" }
          ]
        }
        """;

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    private static PrinterActionDescriptor Action(BambuActions actions, string id) =>
        Assert.Single(actions.Actions(), a => a.Id == id);

    [Fact]
    public void Reconnecting_requires_a_fresh_light_inventory()
    {
        var actions = new BambuActions();
        Assert.False(actions.IsComplete);
        Assert.Empty(actions.Actions());

        actions.ApplyReport(Json(H2LightsOn));
        Assert.True(actions.IsComplete);
        Assert.Single(actions.Actions());

        actions.Reset();
        Assert.False(actions.IsComplete);
        Assert.Empty(actions.Actions());
        Assert.Empty(actions.LightTarget);
        Assert.False(actions.IsLightOn);
        actions.ApplyReport(Json("""{ "command": "push_status", "bed_temper": 26 }"""));
        Assert.False(actions.IsComplete);
        Assert.Empty(actions.Actions());

        Assert.True(actions.ApplyReport(Json(X1cLightOff)));
        Assert.True(actions.IsComplete);
        Assert.False(Assert.Single(actions.Actions()).IsOn);
    }

    [Fact]
    public void A_complete_empty_inventory_is_announced_once()
    {
        var actions = new BambuActions();
        var empty = Json("""{ "command": "push_status", "lights_report": [] }""");

        Assert.True(actions.ApplyReport(empty));
        Assert.True(actions.IsComplete);
        Assert.Empty(actions.Actions());
        Assert.False(actions.ApplyReport(empty));
    }

    [Fact]
    public void The_chamber_light_follows_the_lights_report()
    {
        var actions = new BambuActions();
        Assert.Empty(actions.Actions());

        Assert.True(actions.ApplyReport(Json(X1cLightOn)));
        var light = Action(actions, BambuActions.ChamberLight);
        Assert.Equal(PrinterActionKind.Toggle, light.Kind);
        Assert.Equal(PrinterActionDanger.Low, light.Danger);
        Assert.True(light.IsOn);
        Assert.True(actions.IsLightOn);
        Assert.True(light.IsPinnedByDefault);

        Assert.False(actions.ApplyReport(Json(X1cLightOff)));
        Assert.False(Action(actions, BambuActions.ChamberLight).IsOn);

        // An update without the lights keeps what the last one said.
        Assert.False(actions.ApplyReport(Json("""{ "command": "push_status", "bed_temper": 26 }""")));
        Assert.False(Action(actions, BambuActions.ChamberLight).IsOn);
    }

    [Theory]
    [InlineData(X1cLightOn, new[] { "chamber_light" })]
    [InlineData(H2LightsOn, new[] { "chamber_light", "chamber_light2" })]
    public void Switching_the_light_switches_every_chamber_light_the_printer_reports(string report, string[] nodes)
    {
        var actions = new BambuActions();
        actions.ApplyReport(Json(report));

        var commands = actions.Commands(new PrinterActionRun(BambuActions.ChamberLight, new Dictionary<string, string>(), On: false));

        Assert.Equal(nodes, commands.Select(c => Json(c.Json).GetProperty("system").GetProperty("led_node").GetString()));
        foreach (var command in commands)
        {
            // The fields Bambu Studio sends, apart from the node and its sequence id.
            var system = Json(command.Json).GetProperty("system");
            Assert.Equal("ledctrl", system.GetProperty("command").GetString());
            Assert.Equal("off", system.GetProperty("led_mode").GetString());
            Assert.Equal(500, system.GetProperty("led_on_time").GetInt32());
            Assert.Equal(500, system.GetProperty("led_off_time").GetInt32());
            Assert.Equal(1, system.GetProperty("loop_times").GetInt32());
            Assert.Equal(1000, system.GetProperty("interval_time").GetInt32());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Each_chamber_light_requires_confirmation_after_submission(bool disconnect)
    {
        var actions = new BambuActions();
        actions.ApplyReport(Json(H2LightsOn));
        var run = new PrinterActionRun(BambuActions.ChamberLight, new Dictionary<string, string>(), On: false);
        var commands = actions.Commands(run);
        Assert.Equal(2, commands.Count);
        foreach (var command in commands)
        {
            var replies = new BambuCommandReplies();
            var time = new ManualTimeProvider();
            var timeout = TimeSpan.FromSeconds(10);
            var waiting = BambuCommandReplies.WaitAsync(
                replies.Expect(command), timeout, command.RequiresReply, time, TestContext.Current.CancellationToken);
            if (disconnect)
            {
                replies.FailAll(new NotFoundException("The printer is not connected."));
            }
            else
            {
                time.Advance(timeout);
            }

            await Assert.ThrowsAsync<UnconfirmedCommandException>(() => waiting);
        }
    }

    [Theory]
    [InlineData("success", "", true)]
    [InlineData("fail", "did not find the valid led: chamber_light2", false)]
    public async Task A_light_command_is_answered_in_the_system_object(string result, string reason, bool succeeded)
    {
        var replies = new BambuCommandReplies();
        var command = Payload.SetLed("chamber_light2", on: true);
        var waiting = replies.Expect(command);

        var answered = replies.TryComplete(Json($$"""
            {
              "command": "ledctrl", "interval_time": 1000, "led_mode": "on", "led_node": "chamber_light2",
              "led_off_time": 500, "led_on_time": 500, "loop_times": 1,
              "reason": "{{reason}}", "result": "{{result}}", "sequence_id": "{{command.SequenceId}}"
            }
            """));

        Assert.True(answered);
        Assert.Equal(succeeded, (await waiting).Succeeded);
    }
}
