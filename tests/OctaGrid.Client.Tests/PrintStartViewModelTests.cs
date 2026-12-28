using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>
/// The start dialog: nothing starts until the user confirms the build plate is clear, a plate that cannot start cannot
/// be started, and the choices sent back are the ones on screen.
/// </summary>
public class PrintStartViewModelTests
{
    private static async Task<(PrintStartViewModel Start, PrinterPageTabsTests.FakeCommands Commands)> LoadedAsync(PrintStartPlan? plan)
    {
        var commands = new PrinterPageTabsTests.FakeCommands { Plan = plan };
        var start = new PrintStartViewModel(Guid.NewGuid(), "X1C", "benchy.gcode.3mf", commands);
        await start.LoadCommand.ExecuteAsync(null);
        return (start, commands);
    }

    [Fact]
    public async Task Nothing_starts_until_the_user_says_the_build_plate_is_clear()
    {
        var (start, _) = await LoadedAsync(DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf"));

        Assert.False(start.StartCommand.CanExecute(null));

        start.IsPlateClear = true;

        Assert.True(start.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_first_plate_that_can_start_is_chosen_and_one_that_cannot_is_refused()
    {
        var (start, _) = await LoadedAsync(DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf"));
        start.IsPlateClear = true;

        Assert.True(start.HasPlateChoice);
        Assert.Equal(1, start.SelectedPlate?.Number);

        start.SelectedPlate = start.Plates[1];

        Assert.False(start.StartCommand.CanExecute(null));
        Assert.Equal("No loaded spool matches PETG #000000.", start.SelectedPlate.Problem);
    }

    [Fact]
    public async Task The_choices_are_the_plate_and_the_options_on_screen()
    {
        var (start, _) = await LoadedAsync(DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf"));
        start.Options.Single(o => o.Key == "timelapse").BoolValue = true;

        var choices = start.Choices();

        Assert.Equal(1, choices.Plate);
        Assert.Equal("true", choices.Options?["timelapse"]);
        Assert.Equal("true", choices.Options?["bed_levelling"]);
    }

    [Fact]
    public async Task The_choices_carry_the_filaments_the_user_was_shown()
    {
        var plan = DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf");
        var (start, _) = await LoadedAsync(plan);

        Assert.Equal(plan.Plates[0].Filaments, start.Choices().ShownFilaments);
    }

    [Fact]
    public async Task A_printer_without_choices_only_needs_the_confirmation()
    {
        var (start, _) = await LoadedAsync(plan: null);

        Assert.False(start.HasPlateChoice);
        Assert.False(start.HasOptions);
        start.IsPlateClear = true;

        Assert.True(start.StartCommand.CanExecute(null));
        Assert.Equal(new PrintStartChoices(), start.Choices());
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_says_why_and_cannot_be_started()
    {
        var commands = new PrinterPageTabsTests.FakeCommands { PlanFailure = new NotFoundException("'benchy.gcode.3mf' is not on the printer's SD card.") };
        var start = new PrintStartViewModel(Guid.NewGuid(), "X1C", "benchy.gcode.3mf", commands);

        await start.LoadCommand.ExecuteAsync(null);
        start.IsPlateClear = true;

        Assert.Equal("'benchy.gcode.3mf' is not on the printer's SD card.", start.ErrorMessage);
        Assert.False(start.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_plan_without_plates_says_so_instead_of_leaving_start_disabled_silently()
    {
        var (start, _) = await LoadedAsync(new PrintStartPlan("benchy.gcode.3mf", [], []));
        start.IsPlateClear = true;

        Assert.Equal("The file has no plate to print.", start.ErrorMessage);
        Assert.False(start.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_number_option_is_edited_as_text_and_checked_before_the_start()
    {
        var plan = new PrintStartPlan(
            "benchy.gcode.3mf",
            [new PrintPlate(1)],
            [new SettingField("bed_temp", "Bed temperature", SettingFieldType.Number, Required: false, DefaultValue: "60")]);
        var (start, _) = await LoadedAsync(plan);
        var option = Assert.Single(start.Options);
        start.IsPlateClear = true;

        Assert.True(option.IsTextInput);
        option.Value = "hot";
        start.StartCommand.Execute(null);

        Assert.Equal("Enter a number.", option.Error);

        option.Value = "65";
        Assert.Equal("65", start.Choices().Options?["bed_temp"]);
    }

    [Fact]
    public void A_plate_shows_its_time_weight_and_where_each_filament_comes_from()
    {
        var plate = new PrintPlateViewModel(DesignPrinterCommandsClient.DesignPlan("a.3mf").Plates[0]);

        Assert.Equal("Plate 1: Benchy", plate.Title);
        Assert.Contains(PrintFileText.Weight(15.3)!, plate.Summary, StringComparison.Ordinal);
        Assert.Equal(["AMS A1", "AMS A3"], plate.Filaments.Select(f => f.Source));
        Assert.Equal("#FFFFFF", plate.Filaments[0].ColorHex);
    }

    private static readonly PrinterSpool WhitePla = new("ams:0", "PLA", "FFFFFF") { Label = "AMS A1" };
    private static readonly PrinterSpool RedPla = new("ams:2", "PLA", "D32F2F") { Label = "AMS A3" };

    private static async Task<(PrintStartViewModel Start, PrinterPageTabsTests.FakeCommands Commands)> LoadedWithSpoolsAsync()
    {
        var (start, commands) = await LoadedAsync(DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf"));
        start.ShowSpools(DesignPrinterCommandsClient.DesignSpools);
        start.IsPlateClear = true;
        return (start, commands);
    }

    private static void Choose(PlateFilamentViewModel filament, string spoolId) =>
        filament.SelectedSpool = filament.SpoolOptions.Single(o => o.Id == spoolId);

    [Theory]
    [InlineData("PLA", null, null, false)]
    [InlineData("pla", null, null, false)]
    [InlineData("PETG", null, null, true)]
    [InlineData("", null, null, true)]
    [InlineData("PLA", "left", null, false)]
    [InlineData("PLA", "right", "Feeds the other nozzle", false)]
    [InlineData("PLA", "", "Connected to no nozzle", false)]
    public void Every_spool_is_listed_and_one_that_cannot_feed_the_filament_says_why(string type, string? tools, string? reason, bool isOtherType)
    {
        var filament = new PlateFilament("PLA") { Number = 1, ToolId = "left" };
        var spool = new PrinterSpool("a", type) { ToolIds = tools is null ? null : tools.Length == 0 ? [] : [tools] };

        var option = Assert.Single(SpoolOption.For(filament, [filament], [spool]));
        Assert.Equal(reason, option.Reason);
        Assert.Equal(isOtherType, option.IsOtherType);
    }

    [Fact]
    public void An_external_spool_is_only_for_the_one_filament_of_its_tool()
    {
        var spool = new PrinterSpool("external", "PLA") { IsExternal = true };
        var left = new PlateFilament("PLA") { Number = 1, ToolId = "left" };
        var right = new PlateFilament("PLA") { Number = 2, ToolId = "right" };

        Assert.True(SpoolOption.For(left, [left, right], [spool]).Single().IsUsable);
        Assert.Equal("Only when its nozzle prints one filament", SpoolOption.For(left, [left, right with { ToolId = "left" }], [spool]).Single().Reason);
        var one = new PlateFilament("PLA") { Number = 1 };
        Assert.Equal("Only for a plate with one filament", SpoolOption.For(one, [one, one with { Number = 2 }], [spool]).Single().Reason);
        Assert.Empty(SpoolOption.For(left with { Number = null }, [left with { Number = null }], [spool]));
    }

    [Fact]
    public async Task A_start_the_user_changed_no_spool_of_leaves_the_matching_to_the_connector()
    {
        var (start, _) = await LoadedWithSpoolsAsync();

        Assert.Equal(["ams:0", "ams:2"], start.SelectedPlate!.Filaments.Select(f => f.SelectedSpool?.Id));
        Assert.All(start.SelectedPlate.Filaments, f => Assert.Equal(DesignPrinterCommandsClient.DesignSpools.Count, f.SpoolOptions.Count));
        Assert.Null(start.Choices().Spools);
    }

    [Fact]
    public async Task Choosing_one_spool_names_the_spools_of_every_filament_and_notes_a_shared_one()
    {
        var (start, _) = await LoadedWithSpoolsAsync();
        var filaments = start.SelectedPlate!.Filaments;

        Choose(filaments[0], "ams:2");

        Assert.Equal(
            new Dictionary<int, SpoolChoice> { [1] = new("ams:2", "PLA", "D32F2F"), [2] = new("ams:2", "PLA", "D32F2F") },
            start.Choices().Spools);
        Assert.False(filaments[0].HasWarning);
        Assert.Equal("AMS A3 also prints PLA #D32F2F.", filaments[0].SharedNote);
        Assert.True(start.StartCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_spool_that_changes_or_leaves_must_be_chosen_again(bool isChosen)
    {
        var (start, _) = await LoadedWithSpoolsAsync();
        var filament = start.SelectedPlate!.Filaments[0];
        if (isChosen)
        {
            Choose(filament, "ams:0");
            Choose(filament, "ams:2");
            Choose(filament, "ams:0");
        }

        start.ShowSpools([WhitePla with { Color = "000000" }, RedPla]);

        Assert.Null(filament.SelectedSpool);
        Assert.True(filament.HasWarning);
        Assert.Equal("Choose a spool", filament.Source);
        Assert.False(start.StartCommand.CanExecute(null));

        // The spool coming back is no choice of the user either.
        start.ShowSpools([WhitePla, RedPla]);
        Assert.False(start.StartCommand.CanExecute(null));

        Choose(filament, "ams:0");
        Assert.False(filament.HasWarning);
        Assert.True(start.StartCommand.CanExecute(null));
        Assert.Equal(["ams:0", "ams:2"], start.Choices().Spools!.Values.Select(s => s.SpoolId));
    }

    [Fact]
    public async Task A_spool_that_cannot_feed_the_filament_does_not_start_when_it_is_selected_some_other_way()
    {
        var (start, _) = await LoadedWithSpoolsAsync();

        // The external spool cannot print one of two filaments; the arrow keys can still select it.
        Choose(start.SelectedPlate!.Filaments[0], "holder:254");

        Assert.True(start.SelectedPlate.Filaments[0].HasWarning);
        Assert.False(start.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task What_the_connector_warns_about_is_shown_and_does_not_stop_the_start()
    {
        var plan = new PrintStartPlan("a.3mf", [new PrintPlate(1, Filaments: [new("PLA") { Warning = "Little is left." }])], []);
        var (start, _) = await LoadedAsync(plan);
        start.IsPlateClear = true;
        start.ShowSpools([]);

        Assert.Equal("Little is left.", start.SelectedPlate!.Filaments[0].Caution);
        Assert.True(start.StartCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("PETG", "AMS A1 is PETG, but the file needs PLA. It will print with the file's PLA settings.")]
    [InlineData("", "The type of AMS A1 is not set. Check that it is PLA.")]
    public async Task A_spool_of_another_or_no_type_can_be_chosen_and_the_row_warns(string type, string warning)
    {
        var plan = new PrintStartPlan("a.3mf", [new PrintPlate(1, Filaments: [new("PLA", "161616") { Number = 1 }], Problem: "No PLA.") { NeedsSpools = true }], []);
        var (start, _) = await LoadedAsync(plan);
        start.IsPlateClear = true;
        start.ShowSpools([new PrinterSpool("ams:0", type) { Label = "AMS A1" }]);
        var filament = start.SelectedPlate!.Filaments[0];
        Assert.False(filament.HasCaution);
        Assert.False(start.StartCommand.CanExecute(null));

        Choose(filament, "ams:0");

        Assert.Equal(warning, filament.Caution);
        Assert.False(filament.HasWarning);
        Assert.False(start.SelectedPlate.HasLoadHelp);
        Assert.True(start.StartCommand.CanExecute(null));
        Assert.Equal(new SpoolChoice("ams:0", type), start.Choices().Spools![1]);
    }

    [Fact]
    public async Task A_plate_without_a_matching_spool_lists_what_is_loaded_and_starts_once_the_right_one_is_loaded_and_chosen()
    {
        PlateFilament[] filaments = [new("PLA", "161616") { Number = 1 }, new("PLA", "FFFFFF") { Number = 2 }];
        var plan = new PrintStartPlan("a.3mf", [new PrintPlate(1, Filaments: filaments, Problem: "No loaded spools are set to PLA.") { NeedsSpools = true }], []);
        var (start, _) = await LoadedAsync(plan);
        start.IsPlateClear = true;
        var plate = start.SelectedPlate!;
        Assert.Equal("No loaded spools are set to PLA.", plate.Problem);
        Assert.Equal("Needs a spool", plate.Status);

        var petg = new PrinterSpool("ams:0", "PETG", "161616") { Label = "AMS A1" };
        start.ShowSpools([petg]);

        // Each filament now shows the loaded spool and what to do, so the plate does not say it again.
        Assert.Null(plate.Problem);
        Assert.All(plate.Filaments, f =>
        {
            Assert.True(Assert.Single(f.SpoolOptions) is { IsUsable: true, IsOtherType: true });
            Assert.Null(f.SelectedSpool);
            Assert.Equal("No PLA loaded", f.Source);
        });
        Assert.StartsWith("Load PLA, or choose another loaded spool.", plate.LoadHelp);
        Assert.Equal(["AMS A1"], plate.LoadedSpools.Select(s => s.Label));

        Assert.False(start.StartCommand.CanExecute(null));

        start.ShowSpools([petg, RedPla]);
        Assert.False(plate.HasLoadHelp);
        Choose(plate.Filaments[0], "ams:2");
        Assert.False(start.StartCommand.CanExecute(null));
        Choose(plate.Filaments[1], "ams:2");

        Assert.Null(plate.Status);
        Assert.True(start.StartCommand.CanExecute(null));
        Assert.Equal(["ams:2", "ams:2"], start.Choices().Spools!.Values.Select(s => s.SpoolId));
    }

    [Fact]
    public async Task A_plate_whose_problem_no_spool_solves_stays_blocked()
    {
        var plan = new PrintStartPlan("a.3mf", [new PrintPlate(1, Filaments: [new PlateFilament("PLA") { Number = 1 }], Problem: "Not on this printer.")], []);
        var (start, _) = await LoadedAsync(plan);
        start.IsPlateClear = true;
        start.ShowSpools([WhitePla]);
        Choose(start.SelectedPlate!.Filaments[0], "ams:0");

        Assert.Equal("Not on this printer.", start.SelectedPlate.Problem);
        Assert.False(start.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Unknown_spools_and_another_spool_leave_the_choice_as_it_is()
    {
        var (start, _) = await LoadedWithSpoolsAsync();
        var filament = start.SelectedPlate!.Filaments[0];
        Choose(filament, "ams:2");

        start.ShowSpools(null);
        start.ShowSpools([.. DesignPrinterCommandsClient.DesignSpools, new PrinterSpool("ams:3", "PLA", "00FF00")]);

        Assert.Equal("ams:2", filament.SelectedSpool?.Id);
        Assert.True(start.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Reading_the_file_again_keeps_the_plate_and_options_on_screen()
    {
        var plan = DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf");
        var (start, _) = await LoadedAsync(plan with { Plates = [plan.Plates[0], plan.Plates[0] with { Number = 2 }] });
        start.ShowSpools(DesignPrinterCommandsClient.DesignSpools);
        start.SelectedPlate = start.Plates[1];
        start.Options.Single(o => o.Key == "timelapse").BoolValue = true;

        await start.LoadCommand.ExecuteAsync(null);

        Assert.Equal(2, start.SelectedPlate?.Number);
        Assert.True(start.Options.Single(o => o.Key == "timelapse").BoolValue);
        Assert.NotEmpty(start.Plates[0].Filaments[0].SpoolOptions);
    }

    [Fact]
    public async Task Reading_the_file_again_stays_on_a_blocked_plate_and_keeps_the_spools_chosen_on_another()
    {
        var (start, commands) = await LoadedWithSpoolsAsync();
        commands.Plan = commands.Plan! with
        {
            Plates = [commands.Plan.Plates[0], commands.Plan.Plates[0] with { Number = 2, Problem = "This plate needs an AMS." }],
        };
        await start.LoadCommand.ExecuteAsync(null);
        Choose(start.Plates[0].Filaments[0], "ams:2");
        start.SelectedPlate = start.Plates[1];

        await start.LoadCommand.ExecuteAsync(null);

        Assert.Equal(2, start.SelectedPlate?.Number);
        Assert.False(start.StartCommand.CanExecute(null));
        Assert.Equal("ams:2", start.Plates[0].ChosenSpools()?[1].SpoolId);
    }

    [Fact]
    public async Task A_spool_that_must_be_chosen_again_stays_so_however_often_the_file_is_read()
    {
        var (start, _) = await LoadedWithSpoolsAsync();
        foreach (var filament in start.SelectedPlate!.Filaments)
        {
            Choose(filament, "ams:2");
        }

        start.ShowSpools([WhitePla]);
        await start.LoadCommand.ExecuteAsync(null);
        await start.LoadCommand.ExecuteAsync(null);

        Assert.All(start.SelectedPlate!.Filaments, f => Assert.Null(f.SelectedSpool));
        Assert.False(start.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_spool_removed_before_the_plan_is_shown_is_not_named_until_it_is_back()
    {
        var (start, _) = await LoadedAsync(DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf"));
        start.IsPlateClear = true;

        start.ShowSpools([]);
        Assert.All(start.SelectedPlate!.Filaments, f => Assert.Equal("No PLA loaded", f.Source));
        Assert.NotNull(start.SelectedPlate.LoadHelp);
        Assert.False(start.StartCommand.CanExecute(null));

        // The report can also be older than the plan, so the spool the plan found is taken again without asking.
        start.ShowSpools(DesignPrinterCommandsClient.DesignSpools);
        Assert.Equal("ams:0", start.SelectedPlate.Filaments[0].SelectedSpool?.Id);
        Assert.True(start.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_plate_no_spool_can_start_does_not_ask_for_one()
    {
        PlateFilament[] filaments = [new("PLA") { Number = 1, SpoolId = "ams:0" }, new("PLA") { Number = 2, SpoolId = "ams:0" }];
        var plan = new PrintStartPlan("a.3mf", [new PrintPlate(1, Filaments: filaments, Problem: "Sliced for another printer.")], []);
        var (start, _) = await LoadedAsync(plan);

        foreach (var spool in new[] { WhitePla, WhitePla with { Type = "PETG" } })
        {
            start.ShowSpools([spool]);

            Assert.All(start.SelectedPlate!.Filaments, f =>
            {
                Assert.False(f.ShowsSpoolList);
                Assert.False(f.ShowsSource);
                Assert.False(f.HasWarning);
                Assert.False(f.HasCaution);
                Assert.False(f.IsShared);
            });
        }

        Assert.Equal("Sliced for another printer.", start.SelectedPlate!.Problem);
    }

    [Theory]
    [InlineData("PETG", "FFFFFF", false)]
    [InlineData("", null, false)]
    [InlineData("PLA", "000000", false)]
    [InlineData("PETG", "FFFFFF", true)]
    public async Task A_planned_slot_that_holds_something_else_is_not_selected_for_the_user(string type, string? color, bool isMissingFirst)
    {
        var plan = DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf");
        var filaments = plan.Plates[0].Filaments!;
        var (start, _) = await LoadedAsync(plan with { Plates = [plan.Plates[0] with { Filaments = [filaments[0] with { SpoolColor = "FFFFFF" }, filaments[1]] }] });
        start.IsPlateClear = true;
        if (isMissingFirst)
        {
            start.ShowSpools([RedPla]);
        }

        start.ShowSpools([WhitePla with { Type = type, Color = color }, RedPla, RedPla with { Id = "ams:3" }]);
        var filament = start.SelectedPlate!.Filaments[0];
        Assert.Null(filament.SelectedSpool);
        Assert.False(start.StartCommand.CanExecute(null));

        Choose(start.SelectedPlate.Filaments[1], "ams:3");
        Assert.False(start.StartCommand.CanExecute(null));
        Assert.DoesNotContain(1, start.Choices().Spools!.Keys);
    }

    [Fact]
    public async Task A_report_older_than_the_plan_does_not_make_the_user_choose()
    {
        var (start, _) = await LoadedAsync(DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf"));
        start.IsPlateClear = true;

        start.ShowSpools([WhitePla with { Type = "PETG" }, RedPla]);
        start.ShowSpools([WhitePla, RedPla]);

        Assert.Equal("ams:0", start.SelectedPlate!.Filaments[0].SelectedSpool?.Id);
        Assert.Null(start.Choices().Spools);
        Assert.True(start.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_choice_is_asked_for_again_when_the_file_is_read_while_no_spool_is_listed()
    {
        var (start, _) = await LoadedWithSpoolsAsync();
        foreach (var filament in start.SelectedPlate!.Filaments)
        {
            Choose(filament, "ams:2");
        }

        start.ShowSpools([]);
        await start.LoadCommand.ExecuteAsync(null);
        start.ShowSpools(DesignPrinterCommandsClient.DesignSpools);

        Assert.All(start.SelectedPlate!.Filaments, f => Assert.Null(f.SelectedSpool));
        Assert.False(start.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_filament_without_a_known_spool_can_start_while_nothing_is_listed()
    {
        // An external spool without a type is fed all the same, but the printer reports nothing about it.
        var plan = DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf");
        var (start, _) = await LoadedAsync(plan with
        {
            Plates = [plan.Plates[0] with { Filaments = [new PlateFilament("PLA", "FFFFFF", "External spool") { Number = 1 }] }],
        });
        start.IsPlateClear = true;

        start.ShowSpools([]);

        Assert.Equal("External spool", start.SelectedPlate!.Filaments[0].Source);
        Assert.True(start.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_filament_does_not_name_its_old_spool_once_every_spool_was_removed()
    {
        var (start, _) = await LoadedWithSpoolsAsync();

        start.ShowSpools([]);

        Assert.All(start.SelectedPlate!.Filaments, f => Assert.Equal("No PLA loaded", f.Source));
    }

    [Fact]
    public async Task A_refused_start_says_why_and_can_be_sent_again()
    {
        var (start, commands) = await LoadedWithSpoolsAsync();
        commands.StartFailure = new ValidationException("spools", "The spool was changed.");

        Assert.False(await start.SubmitAsync(start.Choices(), TestContext.Current.CancellationToken));

        Assert.Equal("The spool was changed.", start.StartError);
        Assert.True(start.StartCommand.CanExecute(null));

        commands.StartFailure = null;
        Assert.True(await start.SubmitAsync(start.Choices(), TestContext.Current.CancellationToken));
        Assert.False(start.HasStartError);
        Assert.Single(commands.Started);
    }

    [Fact]
    public async Task A_spool_changed_while_a_start_is_sent_is_offered_once_the_start_is_refused()
    {
        var (start, commands) = await LoadedWithSpoolsAsync();
        Choose(start.SelectedPlate!.Filaments[0], "ams:2");
        var answer = new TaskCompletionSource();
        commands.StartGate = answer.Task;
        commands.StartFailure = new ValidationException("spools", "The spool was changed.");
        var sent = start.SubmitAsync(start.Choices(), TestContext.Current.CancellationToken);

        start.ShowSpools([WhitePla, RedPla with { Color = "00FF00" }]);
        Assert.Equal("ams:2", start.SelectedPlate.Filaments[0].SelectedSpool?.Id);
        answer.SetResult();
        await sent;

        var filament = start.SelectedPlate.Filaments[0];
        Assert.True(filament.IsSpoolGone);
        Assert.Equal("00FF00", filament.SpoolOptions.Single(o => o.Id == "ams:2").Color);
    }

    [Fact]
    public async Task A_plan_that_repeats_a_filament_number_offers_no_spools_for_it()
    {
        var plan = DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf");
        var filaments = plan.Plates[0].Filaments!.Select(f => f with { Number = 1 }).ToList();
        var (start, _) = await LoadedAsync(plan with { Plates = [plan.Plates[0] with { Filaments = filaments }] });

        start.ShowSpools(DesignPrinterCommandsClient.DesignSpools);

        Assert.All(start.SelectedPlate!.Filaments, f => Assert.False(f.HasSpoolOptions));
        Assert.Null(start.Choices().Spools);
    }

    [Fact]
    public async Task A_file_the_agent_could_not_read_leaves_the_start_to_be_corrected()
    {
        var (start, commands) = await LoadedWithSpoolsAsync();

        // As the client gets it, also from the agent in this process.
        commands.StartFailure = AgentError.From(new StorageUnavailableException("The card could not be read.")).ToException();

        Assert.Null(await start.AskAsync(
            async s => await s.SubmitAsync(s.Choices()) ? s.Choices() : null, TestContext.Current.CancellationToken));

        Assert.Equal("The card could not be read.", start.StartError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reading_the_file_again_keeps_a_chosen_spool_or_asks_for_another(bool isChanged)
    {
        var (start, commands) = await LoadedWithSpoolsAsync();
        Choose(start.SelectedPlate!.Filaments[0], "ams:2");
        commands.StartFailure = new ValidationException("print", "The printer is busy.");
        await start.SubmitAsync(start.Choices(), TestContext.Current.CancellationToken);
        if (isChanged)
        {
            commands.Plan = commands.Plan! with
            {
                Plates = [commands.Plan.Plates[0] with { Filaments = [new PlateFilament("PLA", "0000FF", "AMS A1") { Number = 1, SpoolId = "ams:0" }, commands.Plan.Plates[0].Filaments![1]] }],
            };
        }

        await start.LoadCommand.ExecuteAsync(null);

        var filament = start.SelectedPlate!.Filaments[0];
        Assert.Equal(isChanged ? null : "ams:2", filament.SelectedSpool?.Id);
        Assert.Equal(!isChanged, start.StartCommand.CanExecute(null));
        if (!isChanged)
        {
            Assert.Equal(["ams:2", "ams:2"], start.Choices().Spools!.Values.Select(s => s.SpoolId));
        }
    }

    [Fact]
    public async Task A_start_that_may_have_reached_the_printer_is_not_offered_again_and_reaches_the_caller()
    {
        var (start, commands) = await LoadedWithSpoolsAsync();
        commands.StartFailure = new UnconfirmedCommandException("No answer.");

        await Assert.ThrowsAsync<UnconfirmedCommandException>(() => start.AskAsync(
            async s => await s.SubmitAsync(s.Choices()) ? s.Choices() : null, TestContext.Current.CancellationToken));

        Assert.False(start.HasStartError);
    }

    [Fact]
    public async Task The_dialog_follows_the_printers_spools_only_while_it_is_open()
    {
        var printerId = Guid.NewGuid();
        var client = new WatchedPrinters();
        var watcher = new PrinterWatcher(client, new MessageHandler());
        var commands = new PrinterPageTabsTests.FakeCommands { Plan = DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf") };
        var start = new PrintStartViewModel(printerId, "X1C", "benchy.gcode.3mf", commands, watcher: watcher);
        void Report(params PrinterSpool[] spools) => WeakReferenceMessenger.Default.Send(
            new PrinterTelemetryData(new PrinterTelemetry(printerId) { Spools = spools }), printerId);

        await start.AskAsync(
            async s =>
            {
                await client.WaitForAsync([printerId]);
                Report(WhitePla, RedPla);
                await s.LoadCommand.ExecuteAsync(null);
                return null;
            },
            TestContext.Current.CancellationToken);
        Report(WhitePla);
        await client.WaitForAsync([]);

        Assert.Equal(["ams:0", "ams:2"], start.Plates[0].Filaments[0].SpoolOptions.Select(o => o.Id));
    }

    private sealed class WatchedPrinters : IPrinterTelemetryClient
    {
        private readonly Lock _gate = new();
        private IReadOnlyCollection<Guid> _watched = [];
        private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<PrinterBackfill>> WatchAsync(
            IReadOnlyCollection<Guid> printerIds,
            IReadOnlyCollection<Guid> consoleIds,
            IReadOnlyDictionary<Guid, DateTimeOffset>? resume,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _watched = printerIds.ToList();
                _changed.SetResult();
                _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            return Task.FromResult<IReadOnlyList<PrinterBackfill>>([]);
        }

        public async Task WaitForAsync(IReadOnlyCollection<Guid> printerIds)
        {
            while (true)
            {
                Task changed;
                lock (_gate)
                {
                    if (_watched.SequenceEqual(printerIds))
                    {
                        return;
                    }

                    changed = _changed.Task;
                }

                await changed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            }
        }
    }
}
