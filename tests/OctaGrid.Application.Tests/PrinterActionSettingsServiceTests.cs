using Microsoft.EntityFrameworkCore;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Tests;

/// <summary>
/// The printer's own actions (saved with the printer, checked first, pushed to its agent), what users changed about its
/// other actions and their order, and which actions are hidden.
/// </summary>
public sealed class PrinterActionSettingsServiceTests : IDisposable
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly UserPrinterAction Preheat =
        new(Guid.Empty, "Preheat", "M140 S{bed}", PrinterActionDanger.Medium, [UniversalPrinterState.Idle, UniversalPrinterState.Idle])
        {
            Icon = "fire",
            Parameters = [new SettingField("bed", "Bed", SettingFieldType.Number, DefaultValue: "60") { Minimum = 0, Maximum = 110 }],
        };

    private static readonly PrinterActionDescriptor Light =
        new("light", "Light", PrinterActionKind.Toggle, PrinterActionDanger.Low, [UniversalPrinterState.Idle]);

    private readonly AgentLinkFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private PrinterActionSettingsService Service(Data.OctaGridContext context) => _fixture.ActionSettings(context);

    [Fact]
    public async Task A_saved_action_is_listed_with_its_G_code_and_reaches_the_agent_with_the_printer()
    {
        var printer = await _fixture.CreatePrinter();
        Guid id;
        await using (var context = _fixture.NewContext())
        {
            id = (await Service(context).Save(_fixture.UserId, printer.Id, Preheat, None)).Id;
        }

        await using (var context = _fixture.NewContext())
        {
            var listed = Assert.Single(await Service(context).List(_fixture.UserId, printer.Id, None));
            Assert.Equal((id, "M140 S{bed}", "fire"), (listed.Id, listed.Gcode, listed.Icon));
            Assert.Equal([UniversalPrinterState.Idle], listed.AvailableStates);
            Assert.Equal(110, Assert.Single(listed.Parameters).Maximum);

            await new AgentProfilesService(_fixture.Profiles(context), _fixture.Link, new AgentPushGate()).Push(_fixture.AgentId, None);
        }

        var apply = Assert.IsType<ApplyPrinterProfilesRequest>(Assert.Single(_fixture.Link.Sent).Request);
        Assert.Equal(id, Assert.Single(apply.ActionSettings[printer.Id].UserActions).Id);
    }

    [Fact]
    public async Task An_actions_states_and_parameter_types_are_stored_by_name()
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        await Service(context).Save(_fixture.UserId, printer.Id, Preheat with { AvailableStates = [UniversalPrinterState.Printing] }, None);

        var stored = await context.Database
            .SqlQueryRaw<string>("SELECT AvailableStates || ' ' || Parameters AS Value FROM PrinterUserActions")
            .SingleAsync(None);

        Assert.Contains("\"Printing\"", stored, StringComparison.Ordinal);
        Assert.Contains("\"Number\"", stored, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Saving_or_deleting_an_action_tells_the_outbox_the_printer_changed()
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        var saved = await Service(context).Save(_fixture.UserId, printer.Id, Preheat, None);
        await Service(context).Save(_fixture.UserId, printer.Id, saved with { Name = "Warm up" }, None);
        await Service(context).Delete(_fixture.UserId, printer.Id, saved.Id, None);

        var changes = await context.OutboxMessages.CountAsync(m => m.Type == "printer.changed", None);
        Assert.Equal(3, changes);
        Assert.Empty(await Service(context).List(_fixture.UserId, printer.Id, None));
    }

    [Fact]
    public async Task An_action_that_breaks_a_rule_is_not_saved()
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();

        var refused = await Assert.ThrowsAsync<ValidationException>(
            () => Service(context).Save(_fixture.UserId, printer.Id, Preheat with { Gcode = "M140 S{temp}" }, None));

        Assert.Contains("Gcode", refused.Failures.Keys);
        Assert.Empty(await Service(context).List(_fixture.UserId, printer.Id, None));
    }

    [Fact]
    public async Task Changing_an_action_the_printer_does_not_have_is_not_found()
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();

        await Assert.ThrowsAsync<NotFoundException>(
            () => Service(context).Save(_fixture.UserId, printer.Id, Preheat with { Id = Guid.NewGuid() }, None));
    }

    [Fact]
    public async Task A_named_choice_is_saved_with_the_numbers_it_stands_for()
    {
        var printer = await _fixture.CreatePrinter();
        var action = Preheat with
        {
            Gcode = "M104 S{material.nozzle}",
            Parameters = [new SettingField("material", "Material", SettingFieldType.Choice, DefaultValue: "PLA", Choices: ["PLA", "PETG"])],
            ChoiceValues =
            [
                new UserPrinterActionChoice("material", "PLA", new Dictionary<string, double> { ["nozzle"] = 200 }),
                new UserPrinterActionChoice("material", "PETG", new Dictionary<string, double> { ["nozzle"] = 240 }),
            ],
        };
        await using (var context = _fixture.NewContext())
        {
            await Service(context).Save(_fixture.UserId, printer.Id, action, None);
        }

        await using (var context = _fixture.NewContext())
        {
            var listed = Assert.Single(await Service(context).List(_fixture.UserId, printer.Id, None));
            Assert.Equal(["M104 S240"], UserPrinterActionRules.Render(listed, new Dictionary<string, string> { ["material"] = "PETG" }));
        }
    }

    [Fact]
    public async Task A_hidden_action_stays_hidden_for_everyone_until_it_is_shown_again()
    {
        var printer = await _fixture.CreatePrinter();
        await using (var context = _fixture.NewContext())
        {
            await Service(context).SetHidden(_fixture.UserId, printer.Id, "macro:PURGE", true, None);
            await Service(context).SetHidden(_fixture.UserId, printer.Id, "macro:PURGE", true, None);
            await Service(context).SetHidden(_fixture.UserId, printer.Id, "light", true, None);
        }

        await using (var context = _fixture.NewContext())
        {
            Assert.Equal(["macro:PURGE", "light"], (await Service(context).Preferences(_fixture.UserId, printer.Id, None)).Hidden);
            await Service(context).SetHidden(_fixture.UserId, printer.Id, "macro:PURGE", false, None);
        }

        await using var check = _fixture.NewContext();
        Assert.Equal(["light"], (await Service(check).Preferences(_fixture.UserId, printer.Id, None)).Hidden);
    }

    [Fact]
    public async Task The_offered_actions_come_with_everything_saved_about_them()
    {
        var printer = await _fixture.CreatePrinter();
        _fixture.Link.ActionLists[printer.Id] = new PrinterActionsReply([Light]);
        await using (var context = _fixture.NewContext())
        {
            await Service(context).SetPinned(_fixture.UserId, printer.Id, Pins(printer.Version, "light"), None);
            await Service(context).SetHidden(_fixture.UserId, printer.Id, "macro:PURGE", true, None);
            await Service(context).SaveOverride(_fixture.UserId, printer.Id, new PrinterActionOverride("light") { Color = "D64545" }, None);
        }

        await using var check = _fixture.NewContext();
        var offered = await Service(check).Offered(_fixture.UserId, printer.Id, None);

        Assert.Equal("light", Assert.Single(offered.Actions).Id);
        Assert.Equal(["light"], offered.Preferences.Pins.Pinned);
        Assert.Equal(["macro:PURGE"], offered.Preferences.Hidden);
        Assert.Equal("D64545", Assert.Single(offered.Preferences.Overrides).Color);
        Assert.IsType<GetPrinterActionsRequest>(Assert.Single(_fixture.Link.Sent).Request);
    }

    [Fact]
    public async Task What_is_saved_while_the_agent_lists_the_actions_is_in_the_answer()
    {
        var printer = await _fixture.CreatePrinter();
        var answers = new TaskCompletionSource();
        _fixture.Link.ActionListsHang = answers.Task;
        await using var context = _fixture.NewContext();
        var reading = Service(context).Offered(_fixture.UserId, printer.Id, None);

        await using (var other = _fixture.NewContext())
        {
            await Service(other).SetHidden(_fixture.UserId, printer.Id, "light", true, None);
        }

        answers.SetResult();

        Assert.Equal(["light"], (await reading).Preferences.Hidden);
    }

    [Fact]
    public async Task What_is_saved_about_the_actions_can_be_read_without_an_agent()
    {
        var printer = await _fixture.CreatePrinter();
        _fixture.UnassignPrinter(printer.Id);
        await using var context = _fixture.NewContext();

        Assert.Empty((await Service(context).Preferences(_fixture.UserId, printer.Id, None)).Hidden);
        await Assert.ThrowsAsync<ValidationException>(() => Service(context).Offered(_fixture.UserId, printer.Id, None));
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task Deleting_a_hidden_action_forgets_that_it_was_hidden()
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        var saved = await Service(context).Save(_fixture.UserId, printer.Id, Preheat, None);
        await Service(context).SetHidden(_fixture.UserId, printer.Id, UserPrinterActionRules.ActionIdOf(saved.Id), true, None);

        await Service(context).Delete(_fixture.UserId, printer.Id, saved.Id, None);

        Assert.Empty((await Service(context).Preferences(_fixture.UserId, printer.Id, None)).Hidden);
    }

    [Fact]
    public async Task Pinned_actions_keep_their_order_and_a_deleted_one_is_forgotten()
    {
        var printer = await _fixture.CreatePrinter();
        Guid saved;
        await using (var context = _fixture.NewContext())
        {
            var service = Service(context);
            saved = (await service.Save(_fixture.UserId, printer.Id, Preheat, None)).Id;
            await service.SetPinned(_fixture.UserId, printer.Id, Pins((await service.Preferences(_fixture.UserId, printer.Id, None)).Pins.PrinterVersion, "macro:PURGE", UserPrinterActionRules.ActionIdOf(saved), "light"), None);
            await service.SetPinned(_fixture.UserId, printer.Id, Pins((await service.Preferences(_fixture.UserId, printer.Id, None)).Pins.PrinterVersion, "light", UserPrinterActionRules.ActionIdOf(saved), "macro:PURGE"), None);
        }

        await using (var context = _fixture.NewContext())
        {
            var service = Service(context);
            Assert.Equal(["light", UserPrinterActionRules.ActionIdOf(saved), "macro:PURGE"], (await service.Preferences(_fixture.UserId, printer.Id, None)).Pins.Pinned);
            await service.Delete(_fixture.UserId, printer.Id, saved, None);
        }

        await using var check = _fixture.NewContext();
        Assert.Equal(["light", "macro:PURGE"], (await Service(check).Preferences(_fixture.UserId, printer.Id, None)).Pins.Pinned);
    }

    [Fact]
    public async Task An_order_keeps_the_pins_of_actions_it_leaves_out()
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        await Service(context).SetPinned(_fixture.UserId, printer.Id, Pins(printer.Version, "macro:PURGE"), None);

        await Service(context).SetOrder(_fixture.UserId, printer.Id, ["light"], None);

        Assert.Equal(["macro:PURGE"], (await Service(context).Preferences(_fixture.UserId, printer.Id, None)).Pins.Pinned);
    }

    [Fact]
    public async Task Pins_are_action_ids_each_once_and_not_too_many()
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        string[] tooMany = [.. Enumerable.Range(0, Data.Models.Printer.MaxPinnedActions + 1).Select(i => $"macro:{i}")];
        PrinterActionPins[] refused =
        [
            Pins(0, " "), Pins(0, "light", "light"), Pins(0, tooMany),
            new() { PrinterVersion = 0, Unpinned = [" "] }, new() { PrinterVersion = 0, Unpinned = tooMany }, new() { PrinterVersion = 0, Pinned = ["light"], Unpinned = ["light"] },
        ];

        foreach (var pins in refused)
        {
            await Assert.ThrowsAsync<ValidationException>(() => Service(context).SetPinned(_fixture.UserId, printer.Id, pins, None));
        }

        var saved = (await Service(context).Preferences(_fixture.UserId, printer.Id, None)).Pins;
        Assert.Empty(saved.Pinned);
        Assert.Empty(saved.Unpinned);
    }

    [Fact]
    public async Task Unpinned_defaults_are_kept_apart_from_the_pins()
    {
        var printer = await _fixture.CreatePrinter();
        await using (var context = _fixture.NewContext())
        {
            await Service(context).SetPinned(_fixture.UserId, printer.Id, new PrinterActionPins { PrinterVersion = printer.Version, Pinned = ["home"], Unpinned = ["light"] }, None);
        }

        await using var check = _fixture.NewContext();
        var saved = (await Service(check).Preferences(_fixture.UserId, printer.Id, None)).Pins;
        Assert.Equal(["home"], saved.Pinned);
        Assert.Equal(["light"], saved.Unpinned);
    }

    private static PrinterActionPins Pins(long version, params string[] pinned) => new() { PrinterVersion = version, Pinned = pinned };

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Hiding_needs_an_action_id(string actionId)
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();

        await Assert.ThrowsAsync<ValidationException>(() => Service(context).SetHidden(_fixture.UserId, printer.Id, actionId, true, None));
    }

    [Fact]
    public async Task A_changed_action_and_the_order_reach_the_agent_and_a_reset_forgets_the_change()
    {
        var printer = await _fixture.CreatePrinter();
        var change = new PrinterActionOverride("macro:HOME_LAZY")
        {
            Name = " Home ",
            Icon = "home",
            Color = "4C9AFF",
            Danger = PrinterActionDanger.Low,
            AvailableStates = [UniversalPrinterState.Idle, UniversalPrinterState.Idle, UniversalPrinterState.Paused],
        };
        await using (var context = _fixture.NewContext())
        {
            await Service(context).SaveOverride(_fixture.UserId, printer.Id, change, None);
            await Service(context).SetOrder(_fixture.UserId, printer.Id, ["macro:HOME_LAZY", "light"], None);
        }

        await using (var context = _fixture.NewContext())
        {
            var saved = Assert.Single((await Service(context).Preferences(_fixture.UserId, printer.Id, None)).Overrides);
            Assert.Equal(("Home", "home", "4C9AFF", PrinterActionDanger.Low), (saved.Name, saved.Icon, saved.Color, saved.Danger));
            Assert.Equal([UniversalPrinterState.Idle, UniversalPrinterState.Paused], saved.AvailableStates);

            await new AgentProfilesService(_fixture.Profiles(context), _fixture.Link, new AgentPushGate()).Push(_fixture.AgentId, None);
            await Service(context).ResetOverride(_fixture.UserId, printer.Id, "macro:HOME_LAZY", None);
            Assert.Empty((await Service(context).Preferences(_fixture.UserId, printer.Id, None)).Overrides);
        }

        var settings = Assert.IsType<ApplyPrinterProfilesRequest>(Assert.Single(_fixture.Link.Sent).Request).ActionSettings[printer.Id];
        Assert.Equal("Home", Assert.Single(settings.Overrides).Name);
        Assert.Equal(["macro:HOME_LAZY", "light"], settings.Order);
    }

    [Fact]
    public async Task A_change_that_keeps_everything_resets_the_action()
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        await Service(context).SaveOverride(_fixture.UserId, printer.Id, new PrinterActionOverride("light") { Color = "D64545" }, None);

        await Service(context).SaveOverride(_fixture.UserId, printer.Id, new PrinterActionOverride("light"), None);

        Assert.Empty((await Service(context).Preferences(_fixture.UserId, printer.Id, None)).Overrides);
    }

    private static PrinterActionOverride BrokenChange(string problem) => problem switch
    {
        "no action id" => new PrinterActionOverride("") { Name = "Light" },
        "blank name" => new PrinterActionOverride("light") { Name = " " },
        "unknown icon" => new PrinterActionOverride("light") { Icon = "Fire!" },
        "bad colour" => new PrinterActionOverride("light") { Color = "#3FB68B" },
        "unknown danger" => new PrinterActionOverride("light") { Danger = (PrinterActionDanger)7 },
        "no available states" => new PrinterActionOverride("light") { AvailableStates = [] },
        _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, null),
    };

    [Theory]
    [InlineData("no action id")]
    [InlineData("blank name")]
    [InlineData("unknown icon")]
    [InlineData("bad colour")]
    [InlineData("unknown danger")]
    [InlineData("no available states")]
    public async Task A_change_that_breaks_a_rule_is_not_saved(string problem)
    {
        var change = BrokenChange(problem);
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();

        await Assert.ThrowsAsync<ValidationException>(() => Service(context).SaveOverride(_fixture.UserId, printer.Id, change, None));
        Assert.Empty((await Service(context).Preferences(_fixture.UserId, printer.Id, None)).Overrides);
    }

    [Theory]
    [InlineData("light", "light")]
    [InlineData("light", " ")]
    public async Task An_order_lists_each_action_once_by_its_id(string first, string second)
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();

        await Assert.ThrowsAsync<ValidationException>(() => Service(context).SetOrder(_fixture.UserId, printer.Id, [first, second], None));
    }

    [Fact]
    public async Task Deleting_an_action_forgets_its_change_and_place()
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        var saved = await Service(context).Save(_fixture.UserId, printer.Id, Preheat, None);
        var actionId = UserPrinterActionRules.ActionIdOf(saved.Id);
        await Service(context).SaveOverride(_fixture.UserId, printer.Id, new PrinterActionOverride(actionId) { Color = "D64545" }, None);
        await Service(context).SetOrder(_fixture.UserId, printer.Id, [actionId, "light"], None);

        await Service(context).Delete(_fixture.UserId, printer.Id, saved.Id, None);

        Assert.Empty((await Service(context).Preferences(_fixture.UserId, printer.Id, None)).Overrides);
        var stored = await context.Printers.AsNoTracking().SingleAsync(p => p.Id == printer.Id, None);
        Assert.Equal(["light"], stored.ActionOrder);
    }

    [Fact]
    public async Task An_order_keeps_the_change_and_hiding_of_actions_it_leaves_out()
    {
        var printer = await _fixture.CreatePrinter();
        var light = new PrinterActionOverride("chamber-light")
        {
            Name = "Lamp",
            Danger = PrinterActionDanger.High,
            AvailableStates = [UniversalPrinterState.Idle],
        };
        await using (var context = _fixture.NewContext())
        {
            await Service(context).SaveOverride(_fixture.UserId, printer.Id, light, None);
            await Service(context).SetHidden(_fixture.UserId, printer.Id, light.ActionId, true, None);

            await Service(context).SetOrder(_fixture.UserId, printer.Id, ["user:b", "user:a"], None);
        }

        await using var after = _fixture.NewContext();
        var kept = Assert.Single((await Service(after).Preferences(_fixture.UserId, printer.Id, None)).Overrides);
        Assert.Equal((light.ActionId, light.Name, light.Danger), (kept.ActionId, kept.Name, kept.Danger));
        Assert.Equal(light.AvailableStates, kept.AvailableStates);
        Assert.Equal([light.ActionId], (await Service(after).Preferences(_fixture.UserId, printer.Id, None)).Hidden);
    }
}
