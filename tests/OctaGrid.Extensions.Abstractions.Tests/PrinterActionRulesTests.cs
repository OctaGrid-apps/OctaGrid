using OctaGrid.Extensions.Models;

namespace OctaGrid.Extensions.Abstractions.Tests;

public class PrinterActionRulesTests
{
    private static readonly PrinterActionDescriptor Light =
        new("light", "Light", PrinterActionKind.Toggle, PrinterActionDanger.Low, [UniversalPrinterState.Idle]);

    private static readonly PrinterActionDescriptor Macro =
        new("macro", "Macro", PrinterActionKind.Button, PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
        {
            Parameters =
            [
                new SettingField("temperature", "Temperature", SettingFieldType.Number) { Minimum = 0, Maximum = 120 },
                new SettingField("fast", "Fast", SettingFieldType.Boolean, Required: false),
                new SettingField("material", "Material", SettingFieldType.Choice, Required: false, Choices: ["PLA", "PETG"]),
                new SettingField("note", "Note", Required: false),
            ],
        };

    private static Dictionary<string, string> Values(params (string Key, string Value)[] values) =>
        values.ToDictionary(v => v.Key, v => v.Value);

    [Fact]
    public void An_action_that_declares_a_parameter_twice_is_refused_instead_of_throwing()
    {
        var twice = Macro with
        {
            Parameters = [new SettingField("speed", "Speed", SettingFieldType.Text), new SettingField("speed", "Speed again", SettingFieldType.Text)],
        };

        Assert.Equal(["speed"], PrinterActionRules.Validate(twice, new PrinterActionRun("macro", Values())).Keys);
    }

    [Fact]
    public void A_run_that_fits_its_action_has_no_problems()
    {
        Assert.Empty(PrinterActionRules.Validate(Light, new PrinterActionRun("light", Values(), On: true)));
        Assert.Empty(PrinterActionRules.Validate(
            Macro,
            new PrinterActionRun("macro", Values(("temperature", "60.5"), ("fast", "True"), ("material", "PETG"), ("note", "first layer")))));
    }

    [Fact]
    public void A_toggle_must_say_the_state_to_switch_to_and_a_button_must_not()
    {
        Assert.Equal(["on"], PrinterActionRules.Validate(Light, new PrinterActionRun("light", Values())).Keys);
        Assert.Equal(["on"], PrinterActionRules.Validate(Macro, new PrinterActionRun("macro", Values(("temperature", "60")), On: true)).Keys);
    }

    [Theory]
    [InlineData("temperature", null)]
    [InlineData("temperature", "-1")]
    [InlineData("temperature", "120.1")]
    [InlineData("temperature", "1e400")]
    [InlineData("temperature", "sixty")]
    [InlineData("fast", "yes")]
    [InlineData("material", "pla")]
    [InlineData("note", "G28\nM112")]
    [InlineData("gcode", "M112")]
    public void A_value_the_action_does_not_allow_is_a_problem_of_its_field(string key, string? value)
    {
        var values = Values(("temperature", "60"));
        if (value is null)
        {
            values.Remove(key);
        }
        else
        {
            values[key] = value;
        }

        var problems = PrinterActionRules.Validate(Macro, new PrinterActionRun("macro", values));

        Assert.Equal([key], problems.Keys);
    }

    [Fact]
    public void A_value_longer_than_the_limit_is_refused()
    {
        var problems = PrinterActionRules.Validate(
            Macro, new PrinterActionRun("macro", Values(("temperature", "60"), ("note", new string('x', PrinterActionRules.MaxValueLength + 1)))));

        Assert.Equal(["note"], problems.Keys);
    }

    [Fact]
    public void A_number_parameter_without_limits_refuses_every_value()
    {
        var unbounded = Macro with { Parameters = [new SettingField("temperature", "Temperature", SettingFieldType.Number)] };

        Assert.Equal(["temperature"], PrinterActionRules.Validate(unbounded, new PrinterActionRun("macro", Values(("temperature", "60")))).Keys);
    }

    [Theory]
    [InlineData("lightbulb", true)]
    [InlineData("arrow-sync", true)]
    [InlineData("text-bullet-list-square-clock", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("Lightbulb", false)]
    [InlineData("light bulb", false)]
    [InlineData("fluent:lightbulb", false)]
    [InlineData("../lightbulb", false)]
    [InlineData("lightbulb_20", false)]
    public void An_icon_name_is_lowercase_letters_digits_and_hyphens(string? icon, bool valid)
    {
        Assert.Equal(valid, PrinterActionRules.IsIconName(icon));
    }

    [Fact]
    public void An_icon_name_has_at_most_64_characters()
    {
        Assert.True(PrinterActionRules.IsIconName(new string('a', PrinterActionRules.MaxIconLength)));
        Assert.False(PrinterActionRules.IsIconName(new string('a', PrinterActionRules.MaxIconLength + 1)));
    }
}
