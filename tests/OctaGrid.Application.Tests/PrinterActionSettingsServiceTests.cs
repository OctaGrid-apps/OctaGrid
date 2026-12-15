using Microsoft.EntityFrameworkCore;
using OctaGrid.Application.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Tests;

/// <summary>The printer's own actions (saved with the printer, checked first, pushed to its agent) and which actions are hidden.</summary>
public sealed class PrinterActionSettingsServiceTests : IDisposable
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly UserPrinterAction Preheat =
        new(Guid.Empty, "Preheat", "M140 S{bed}", PrinterActionDanger.Medium, [UniversalPrinterState.Idle, UniversalPrinterState.Idle])
        {
            Icon = "fire",
            Parameters = [new SettingField("bed", "Bed", SettingFieldType.Number, DefaultValue: "60") { Minimum = 0, Maximum = 110 }],
        };

    private readonly AgentLinkFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static PrinterActionSettingsService Service(Data.OctaGridContext context) => new(context, TestAccess.For(context));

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

            await new AgentProfilesService(_fixture.Profiles(context), _fixture.Link).Push(_fixture.AgentId, None);
        }

        var apply = Assert.IsType<ApplyPrinterProfilesRequest>(Assert.Single(_fixture.Link.Sent).Request);
        Assert.Equal(id, Assert.Single(apply.UserActions[printer.Id]).Id);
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
            Assert.Equal(["macro:PURGE", "light"], await Service(context).Hidden(_fixture.UserId, printer.Id, None));
            await Service(context).SetHidden(_fixture.UserId, printer.Id, "macro:PURGE", false, None);
        }

        await using (var check = _fixture.NewContext())
        {
            Assert.Equal(["light"], await Service(check).Hidden(_fixture.UserId, printer.Id, None));
        }
    }

    [Fact]
    public async Task Deleting_a_hidden_action_forgets_that_it_was_hidden()
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        var saved = await Service(context).Save(_fixture.UserId, printer.Id, Preheat, None);
        await Service(context).SetHidden(_fixture.UserId, printer.Id, UserPrinterActionRules.ActionIdOf(saved.Id), true, None);

        await Service(context).Delete(_fixture.UserId, printer.Id, saved.Id, None);

        Assert.Empty(await Service(context).Hidden(_fixture.UserId, printer.Id, None));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Hiding_needs_an_action_id(string actionId)
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();

        await Assert.ThrowsAsync<ValidationException>(() => Service(context).SetHidden(_fixture.UserId, printer.Id, actionId, true, None));
    }
}
