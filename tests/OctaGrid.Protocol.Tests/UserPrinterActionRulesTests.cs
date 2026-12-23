using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Protocol.Tests;

/// <summary>What a user's action may hold, and how its G-code is filled in before it reaches a printer.</summary>
public class UserPrinterActionRulesTests
{
    private static readonly SettingField Bed = new("bed", "Bed", SettingFieldType.Number, DefaultValue: "60") { Minimum = 0, Maximum = 110 };
    private static readonly SettingField Material = new("material", "Material", SettingFieldType.Choice, Choices: ["PLA", "PETG"]);
    private static readonly SettingField Macro = new("macro", "Macro", SettingFieldType.Text);

    private static UserPrinterAction Action(string gcode, params SettingField[] parameters) =>
        new(Guid.NewGuid(), "Preheat", gcode, PrinterActionDanger.Medium, [UniversalPrinterState.Idle]) { Parameters = parameters };

    [Fact]
    public void A_well_formed_action_passes()
    {
        Assert.Empty(UserPrinterActionRules.Validate(Action("M140 S{bed}\nSET_MATERIAL M={material}\n{macro}", Bed, Material, Macro)));
    }

    [Theory]
    [InlineData("M140 S{temp}", "{temp} is not a parameter")]
    [InlineData("M140 S{bed", "Use braces only around a parameter key")]
    [InlineData("SET_GCODE_VARIABLE VALUE={ 1 }", "Use braces only around a parameter key")]
    [InlineData("", "Write the G-code to send")]
    public void G_code_that_could_reach_the_printer_as_written_is_refused(string gcode, string expected)
    {
        var failures = UserPrinterActionRules.Validate(Action(gcode, Bed));

        Assert.Contains(failures["Gcode"], m => m.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void Nulls_from_json_are_refused_and_do_not_throw()
    {
        var nullParameter = Action("G28", [null!]);
        var nullKey = Action("G28", Bed with { Key = null! });
        var nullChoice = Action("G28", Material) with { ChoiceValues = [null!] };
        var nullLists = Action("G28") with { Parameters = null!, ChoiceValues = null! };

        Assert.Contains("Parameters", UserPrinterActionRules.Validate(nullParameter));
        Assert.Contains("Parameters", UserPrinterActionRules.Validate(nullKey));
        Assert.Contains("ChoiceValues", UserPrinterActionRules.Validate(nullChoice));
        Assert.Empty(UserPrinterActionRules.Validate(nullLists));
    }

    [Fact]
    public void Lists_longer_than_allowed_are_refused_before_they_are_compared()
    {
        var names = Enumerable.Range(0, UserPrinterActionRules.MaxChoices + 1).Select(i => $"C{i}").ToList();
        var values = names.Select(n => new UserPrinterActionChoice("material", n, new Dictionary<string, double> { ["bed"] = 60 })).ToList();
        var tooMany = Enumerable.Repeat(values[0], (UserPrinterActionRules.MaxParameters * UserPrinterActionRules.MaxChoices) + 1).ToList();

        // Only the list itself is reported: the G-code, wrong here too, is not looked at.
        Assert.Equal(["Parameters.material"], UserPrinterActionRules.Validate(Action("{x}", Material with { Choices = names }) with { ChoiceValues = values }).Keys);
        Assert.Equal(["ChoiceValues"], UserPrinterActionRules.Validate(Action("{x}", Material) with { ChoiceValues = tooMany }).Keys);
    }

    [Fact]
    public void A_problem_that_repeats_is_reported_once()
    {
        Assert.Single(UserPrinterActionRules.Validate(Action("{x}{x}\n{x}"))["Gcode"]);
    }

    [Fact]
    public void Everything_a_parameter_holds_is_bounded()
    {
        var zeros = new string('0', UserPrinterActionRules.MaxTextLength + 1);

        Assert.Contains("Parameters.bed", UserPrinterActionRules.Validate(Action("G28", Bed with { DefaultValue = zeros })));
        Assert.Contains("Parameters.bed", UserPrinterActionRules.Validate(Action("G28", Bed with { Help = new string('a', UserPrinterActionRules.MaxDescriptionLength + 1) })));
        Assert.Contains("Parameters.bed", UserPrinterActionRules.Validate(Action("G28", Bed with { Choices = ["PLA"] })));
        Assert.Contains("Parameters.macro", UserPrinterActionRules.Validate(Action("G28", Macro with { Choices = ["PLA"] })));
        Assert.Empty(UserPrinterActionRules.Validate(Action("G28", Bed with { Help = "Up to 110", Choices = [] })));
    }

    [Fact]
    public void More_than_the_most_commands_is_refused()
    {
        var gcode = string.Join('\n', Enumerable.Repeat("G4 P10", UserPrinterActionRules.MaxLines + 1));

        Assert.True(UserPrinterActionRules.Validate(Action(gcode)).ContainsKey("Gcode"));
    }

    [Theory]
    [InlineData(SettingFieldType.Number, null, null)]
    [InlineData(SettingFieldType.Url, null, null)]
    [InlineData(SettingFieldType.Boolean, null, null)]
    [InlineData(SettingFieldType.Choice, null, "PLA;PETG M112")]
    public void A_parameter_that_is_not_bounded_is_refused(SettingFieldType type, double? max, string? choices)
    {
        var parameter = new SettingField("x", "X", type, Choices: choices?.Split(';')) { Minimum = 0, Maximum = max };

        Assert.True(UserPrinterActionRules.Validate(Action("G1 X{x}", parameter)).ContainsKey("Parameters.x"));
    }

    [Fact]
    public void A_parameter_is_not_a_connection_address_with_encrypted_schemes()
    {
        var parameter = Bed with { EncryptedSchemes = ["https"] };

        Assert.True(UserPrinterActionRules.Validate(Action("M140 S{bed}", parameter)).ContainsKey("Parameters.bed"));
    }

    [Theory]
    [InlineData(PrinterActionDanger.Low, true)]
    [InlineData(PrinterActionDanger.High, true)]
    [InlineData((PrinterActionDanger)7, false)]
    public void A_users_action_may_have_any_danger_level(PrinterActionDanger danger, bool accepted)
    {
        Assert.Equal(accepted, !UserPrinterActionRules.Validate(Action("G28") with { Danger = danger }).ContainsKey("Danger"));
    }

    [Theory]
    [InlineData("3fb68B", true)]
    [InlineData("#3FB68B", false)]
    [InlineData("3FB68", false)]
    [InlineData("GGGGGG", false)]
    public void A_colour_is_six_hex_digits(string color, bool accepted)
    {
        Assert.Equal(accepted, !UserPrinterActionRules.Validate(Action("G28") with { Color = color }).ContainsKey("Color"));
    }

    [Fact]
    public void Values_are_filled_in_and_numbers_written_the_same_in_every_culture()
    {
        var action = Action("M140 S{bed}\n\n  SET_MATERIAL M={material}  ", Bed, Material);

        var commands = UserPrinterActionRules.Render(action, new Dictionary<string, string> { ["bed"] = "62.5", ["material"] = "PETG" });

        Assert.Equal(["M140 S62.5", "SET_MATERIAL M=PETG"], commands);
    }

    [Theory]
    [InlineData("-0.000001", "G1 Z0")]
    [InlineData("-0.000004", "G1 Z0")]
    [InlineData("-0.00001", "G1 Z-0.00001")]
    [InlineData("0.123456", "G1 Z0.12346")]
    public void A_number_is_sent_with_at_most_five_decimals_and_never_as_minus_zero(string value, string expected)
    {
        var offset = new SettingField("z", "Z", SettingFieldType.Number, DefaultValue: "0") { Minimum = -1, Maximum = 1 };

        Assert.Equal([expected], UserPrinterActionRules.Render(Action("G1 Z{z}", offset), new Dictionary<string, string> { ["z"] = value }));
    }

    [Fact]
    public void A_missing_value_takes_the_default()
    {
        Assert.Equal(["M140 S60"], UserPrinterActionRules.Render(Action("M140 S{bed}", Bed), new Dictionary<string, string>()));
    }

    [Theory]
    [InlineData("macro", "HOME M112")]
    [InlineData("macro", "HOME;M112")]
    [InlineData("macro", "HOME\nM112")]
    [InlineData("bed", "1e400")]
    [InlineData("bed", "120")]
    [InlineData("material", "ABS")]
    public void A_value_that_could_add_a_command_or_exceed_its_limits_is_refused(string key, string value)
    {
        var action = Action("M140 S{bed}\nSET_MATERIAL M={material}\n{macro}", Bed, Material, Macro);
        var arguments = new Dictionary<string, string> { ["bed"] = "60", ["material"] = "PLA", ["macro"] = "HOME", [key] = value };

        Assert.Throws<ValidationException>(() => UserPrinterActionRules.Render(action, arguments));
    }

    [Fact]
    public void A_filled_in_line_longer_than_a_console_command_is_refused()
    {
        var action = Action(new string('G', 250) + "{macro}", Macro);

        Assert.Throws<ValidationException>(() =>
            UserPrinterActionRules.Render(action, new Dictionary<string, string> { ["macro"] = new string('A', 20) }));
    }

    [Fact]
    public void The_agent_offers_it_as_a_users_button_under_its_own_id()
    {
        var action = Action("G28", Bed);

        var descriptor = UserPrinterActionRules.ToDescriptor(action);

        Assert.Equal(UserPrinterActionRules.ActionIdOf(action.Id), descriptor.Id);
        Assert.StartsWith(UserPrinterActionRules.IdPrefix, descriptor.Id, StringComparison.Ordinal);
        Assert.Equal((PrinterActionKind.Button, PrinterActionSource.UserDefined), (descriptor.Kind, descriptor.Source));
        Assert.Same(action.Parameters, descriptor.Parameters);
    }

    private static UserPrinterAction Preheat(string gcode, params UserPrinterActionChoice[] choices) =>
        Action(gcode, new SettingField("material", "Material", SettingFieldType.Choice, DefaultValue: "PLA", Choices: choices.Select(c => c.Name).ToList()))
            with
        { ChoiceValues = choices };

    private static UserPrinterActionChoice Choice(string name, double nozzle, double bed) =>
        new("material", name, new Dictionary<string, double> { ["nozzle"] = nozzle, ["bed"] = bed });

    [Fact]
    public void A_named_choice_fills_in_the_numbers_it_stands_for()
    {
        var action = Preheat("M104 S{material.nozzle}\nM140 S{material.bed}", Choice("PLA", 200, 60), Choice("PETG Blend", 240, 80.5));

        Assert.Empty(UserPrinterActionRules.Validate(action));
        Assert.Equal(["M104 S240", "M140 S80.5"], UserPrinterActionRules.Render(action, new Dictionary<string, string> { ["material"] = "PETG Blend" }));
        Assert.Equal(["M104 S200", "M140 S60"], UserPrinterActionRules.Render(action, new Dictionary<string, string>()));
    }

    [Fact]
    public void A_choice_that_is_not_one_of_the_named_ones_is_refused_when_it_runs()
    {
        var action = Preheat("M104 S{material.nozzle}", Choice("PLA", 200, 60));

        Assert.Throws<ValidationException>(() => UserPrinterActionRules.Render(action, new Dictionary<string, string> { ["material"] = "ABS" }));
    }

    [Theory]
    [InlineData("M104 S{material}", "Use the values of material's choices")]
    [InlineData("M104 S{material.flow}", "{material.flow} is not a parameter")]
    public void G_code_reads_a_named_choice_only_through_its_values(string gcode, string expected)
    {
        var failures = UserPrinterActionRules.Validate(Preheat(gcode, Choice("PLA", 200, 60)));

        Assert.Contains(failures["Gcode"], m => m.Contains(expected, StringComparison.Ordinal));
    }

    private static UserPrinterActionChoice[] UnboundedChoices(string problem) => problem switch
    {
        "missing value" => [Choice("PLA", 200, 60), new UserPrinterActionChoice("material", "PETG", new Dictionary<string, double> { ["nozzle"] = 240 })],
        "not a number" => [Choice("PLA", double.NaN, 60)],
        "too large" => [Choice("PLA", 2_000_000, 60)],
        "braces in name" => [Choice("P{LA}", 200, 60)],
        "repeated name" => [Choice("PLA", 200, 60), Choice("PLA", 210, 60)],
        "bad value key" => [new UserPrinterActionChoice("material", "PLA", new Dictionary<string, double> { ["Bad key"] = 1 })],
        _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, null),
    };

    [Theory]
    [InlineData("missing value")]
    [InlineData("not a number")]
    [InlineData("too large")]
    [InlineData("braces in name")]
    [InlineData("repeated name")]
    [InlineData("bad value key")]
    public void Named_choices_must_all_hold_the_same_bounded_numbers(string problem)
    {
        var failures = UserPrinterActionRules.Validate(Preheat("M104 S{material.nozzle}", UnboundedChoices(problem)));

        Assert.True(failures.ContainsKey("Parameters.material"));
    }

    [Fact]
    public void Values_for_a_parameter_that_is_not_a_choice_are_refused()
    {
        var action = Action("M140 S{bed}", Bed) with { ChoiceValues = [new UserPrinterActionChoice("bed", "60", new Dictionary<string, double> { ["t"] = 60 })] };

        Assert.True(UserPrinterActionRules.Validate(action).ContainsKey("ChoiceValues"));
    }
}
