using System.Text.Json;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;
using OctaGrid.PrintFiles;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// The spools a Bambu printer reports in telemetry, and a start from the spools the user chose. The reports are
/// recorded from an H2D and an H2S and shortened to what is read.
/// </summary>
public class BambuSpoolTests
{
    private const string H2D = "Bambu Lab H2D";
    private const string H2S = "Bambu Lab H2S";

    private const string H2DIdle = """
        {"ams": {"ams": [{"id": "0", "info": "1003", "tray": [{"id": "0", "state": 0}, {"id": "1", "tray_type": "PETG", "tray_color": "161616FF", "state": 11}, {"id": "2", "tray_type": "PLA", "tray_color": "161616FF", "state": 11}, {"id": "3", "state": 0}]}], "ams_exist_bits": "1", "tray_exist_bits": "6"}, "vir_slot": [{"id": "254", "tray_type": "PLA", "tray_color": "FFFFFFFF"}, {"id": "255", "tray_type": "PLA", "tray_color": "00000000"}]}
        """;

    private const string H2DRecoloured = """
        {"ams": {"ams": [{"id": "0", "info": "1003", "tray": [{"id": "0", "state": 0}, {"id": "1", "tray_type": "PETG", "tray_color": "161616FF", "state": 11}, {"id": "2", "tray_type": "PLA", "tray_color": "F72323FF", "state": 11}, {"id": "3", "state": 0}]}], "ams_exist_bits": "1", "tray_exist_bits": "6"}, "vir_slot": [{"id": "254", "tray_type": "PLA", "tray_color": "FFFFFFFF"}, {"id": "255", "tray_type": "PLA", "tray_color": "00000000"}]}
        """;

    private const string H2SLoaded = """
        {"ams": {"ams": [{"id": "0", "info": "10001003", "tray": [{"id": "0", "tray_type": "PETG", "tray_color": "161616FF", "state": 11}, {"id": "1", "state": 0}, {"id": "2", "tray_type": "PETG", "tray_color": "FFFFFFFF", "state": 11}, {"id": "3", "state": 0}]}], "ams_exist_bits": "1", "tray_exist_bits": "5"}, "vir_slot": [{"id": "255", "tray_type": "PETG", "tray_color": "161616FF"}]}
        """;

    private const string H2SRemoved = """
        {"ams": {"ams": [{"id": "0", "info": "10001003", "tray": [{"id": "0", "state": 10}, {"id": "1", "state": 0}, {"id": "2", "tray_type": "PETG", "tray_color": "FFFFFFFF", "state": 11}, {"id": "3", "state": 0}]}], "ams_exist_bits": "1", "tray_exist_bits": "4"}, "vir_slot": [{"id": "255", "tray_type": "PETG", "tray_color": "161616FF"}]}
        """;

    private const string H2SReinserted = """
        {"ams": {"ams": [{"id": "0", "info": "10001003", "tray": [{"id": "0", "tray_type": "PETG", "tray_color": "161616FF", "state": 11}, {"id": "1", "state": 0}, {"id": "2", "tray_type": "PETG", "tray_color": "FFFFFFFF", "state": 11}, {"id": "3", "state": 0}]}], "ams_exist_bits": "1", "tray_exist_bits": "5"}, "vir_slot": [{"id": "255", "tray_type": "PETG", "tray_color": "161616FF"}]}
        """;

    // The type of the first spool was cleared in Bambu Studio; the spool itself stayed in the AMS.
    private const string H2SCleared = """
        {"ams": {"ams": [{"id": "0", "info": "10001003", "tray": [{"id": "0", "tray_type": "", "tray_color": "FFFFFF00", "state": 27}, {"id": "1", "state": 0}, {"id": "2", "tray_type": "PETG", "tray_color": "FFFFFFFF", "state": 11}, {"id": "3", "state": 0}]}], "ams_exist_bits": "1", "tray_exist_bits": "5"}, "vir_slot": [{"id": "255", "tray_type": "PETG", "tray_color": "161616FF"}]}
        """;

    private static JsonElement Print(string json) => JsonElement.Parse(json);

    private static BambuLoadedFilaments Loaded(string report)
    {
        var tracker = new BambuAmsTracker();
        tracker.Apply(Print(report));
        return tracker.Loaded;
    }

    private static BambuPlate Plate(params BambuPlateFilament[] filaments) => new(1, filaments);

    private static BambuPlateFilament Filament(int id, string type, int? nozzle = null) => new(id, type, "123456") { Nozzle = nozzle };

    private static Dictionary<int, SpoolChoice> Chosen(params (int Filament, SpoolChoice Spool)[] choices) =>
        choices.ToDictionary(c => c.Filament, c => c.Spool);

    private static BambuFilamentMapping Applied(string productName, string report, BambuPlate plate, Dictionary<int, SpoolChoice> choices)
    {
        Assert.True(BambuFilamentMatcher.TryApply(productName, plate, Loaded(report), choices, out var mapping, out var problem), problem);
        return mapping;
    }

    private static string Refused(string productName, string report, BambuPlate plate, Dictionary<int, SpoolChoice> choices)
    {
        Assert.False(BambuFilamentMatcher.TryApply(productName, plate, Loaded(report), choices, out _, out var problem));
        return problem;
    }

    private static JsonElement Command(string productName, BambuFilamentMapping mapping) =>
        Print(Payload.PrintProjectFile(ProjectFileOptions.ForFile(productName, "a.gcode.3mf", 1, mapping)).Json).GetProperty("print");

    [Fact]
    public void The_telemetry_lists_each_loaded_spool_and_the_nozzle_it_feeds()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        Assert.Null(mapper.Snapshot().Spools);

        mapper.Apply(Print(H2DIdle));

        var spools = mapper.Snapshot().Spools!;
        Assert.Equal(["ams:1", "ams:2", "holder:254", "holder:255"], spools.Select(s => s.Id));
        Assert.Equal(["AMS A2", "AMS A3", "External spool (left)", "External spool (right)"], spools.Select(s => s.Label));
        Assert.Equal(["extruder0", "extruder0", "extruder1", "extruder0"], spools.Select(s => Assert.Single(s.ToolIds!)));
        Assert.Equal([false, false, true, true], spools.Select(s => s.IsExternal));
        Assert.Equal(["161616", "161616", "FFFFFF", null], spools.Select(s => s.Color));
    }

    [Fact]
    public void On_a_printer_with_one_nozzle_a_spool_feeds_any_tool()
    {
        Assert.All(Loaded(H2SLoaded).ToSpools()!, s => Assert.Null(s.ToolIds));
    }

    [Fact]
    public void An_AMS_connected_to_no_nozzle_is_listed_as_feeding_none()
    {
        var spools = Loaded(H2DIdle.Replace("\"1003\"", "\"1E03\"")).ToSpools()!;

        Assert.Empty(spools.Single(s => s.Id == "ams:1").ToolIds!);
    }

    [Fact]
    public void Only_a_report_that_changes_a_spool_is_a_change()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(Print(H2DIdle));

        Assert.False(mapper.Apply(Print(H2DIdle)));
        Assert.True(mapper.Apply(Print(H2DRecoloured)));
        Assert.Equal("F72323", mapper.Snapshot().Spools!.Single(s => s.Id == "ams:2").Color);
    }

    [Fact]
    public void A_removed_spool_disappears_and_comes_back_when_it_is_inserted_again()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(Print(H2SLoaded));
        var before = mapper.Snapshot().Spools!;

        Assert.True(mapper.Apply(Print(H2SRemoved)));
        Assert.DoesNotContain(mapper.Snapshot().Spools!, s => s.Id == "ams:0");

        Assert.True(mapper.Apply(Print(H2SReinserted)));
        Assert.Equal(before, mapper.Snapshot().Spools!);
    }

    [Fact]
    public void A_spool_whose_type_was_cleared_is_still_listed_without_a_type_or_colour()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(Print(H2SLoaded));

        Assert.True(mapper.Apply(Print(H2SCleared)));

        Assert.Equal(new PrinterSpool("ams:0", string.Empty) { Label = "AMS A1" }, mapper.Snapshot().Spools![0]);
        Assert.Equal(3, mapper.Snapshot().Spools!.Count);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("4")]
    public void A_slot_without_a_type_that_the_printer_says_is_empty_is_not_listed(string bits)
    {
        var spools = Loaded(H2SCleared.Replace("\"tray_exist_bits\": \"5\"", $"\"tray_exist_bits\": \"{bits}\"")).ToSpools()!;

        Assert.DoesNotContain(spools, s => s.Id == "ams:0");
    }

    [Fact]
    public void A_spool_without_a_type_prints_only_when_it_is_chosen()
    {
        var plate = Plate(Filament(1, "PLA"));
        Assert.False(BambuFilamentMatcher.TryMatch(H2S, plate, Loaded(H2SCleared), out _, out _));
        Assert.True(BambuFilamentMatcher.CanChooseSpools(H2S, plate, Loaded(H2SCleared)));

        var print = Command(H2S, Applied(H2S, H2SCleared, plate, Chosen((1, new SpoolChoice("ams:0", string.Empty)))));

        // As Bambu Studio named the slot to the H2S, which took the start.
        Assert.Equal("[0]", print.GetProperty("ams_mapping").GetRawText());
        Assert.True(print.GetProperty("use_ams").GetBoolean());
    }

    [Fact]
    public void No_spool_can_be_chosen_for_a_filament_whose_type_the_file_does_not_say()
    {
        var plate = Plate(Filament(1, string.Empty));

        Assert.False(BambuFilamentMatcher.CanChooseSpools(H2S, plate, Loaded(H2SCleared)));
        Assert.Equal(
            "The file does not say which type each filament is. Slice it again.",
            Refused(H2S, H2SCleared, plate, Chosen((1, new SpoolChoice("ams:0", string.Empty)))));

        // A printer without an AMS and without a type on its external spool has nothing to compare, as before.
        Assert.True(BambuFilamentMatcher.TryMatch(H2S, plate, Loaded("""{ "ams": { "ams": [] }, "vt_tray": { "id": "254", "tray_type": "" } }"""), out _, out _));
    }

    [Fact]
    public void A_file_sliced_for_another_model_names_both_and_does_not_start()
    {
        const string problem = "This file was sliced for a Bambu Lab H2S, but this printer is a Bambu Lab H2D. Slice it again for this printer.";
        var plate = Plate(Filament(1, "PETG")) with { PrinterModelId = "O1S" };

        Assert.False(BambuFilamentMatcher.TryMatch("Bambu Lab H2D", plate, Loaded(H2DIdle), out _, out var matchProblem));
        Assert.Equal(problem, matchProblem);
        Assert.False(BambuFilamentMatcher.CanChooseSpools("Bambu Lab H2D", plate, Loaded(H2DIdle)));
        Assert.Equal(problem, Refused("Bambu Lab H2D", H2DIdle, plate, Chosen((1, new SpoolChoice("ams:1", "PETG", "161616")))));
    }

    // The models that may share files are the ones Bambu Studio lists as compatible.
    [Theory]
    [InlineData("O1S", "Bambu Lab H2S", true)]
    [InlineData("O1S", "bambu lab h2s", true)]
    [InlineData("O1D", "Bambu Lab H2S", false)]
    [InlineData("N7", "Bambu Lab H2S", false)]
    [InlineData("C12", "Bambu Lab X1-Carbon", true)]
    [InlineData("BL-P001", "Bambu Lab P1S", true)]
    [InlineData("N2S", "Bambu Lab P1S", false)]
    [InlineData("N1", "Bambu Lab A1", false)]
    [InlineData("O1E", "Bambu Lab H2D", true)]
    [InlineData(null, "Bambu Lab H2S", true)]
    [InlineData("NEW", "Bambu Lab H2S", true)]
    [InlineData("O1D", "", true)]
    [InlineData("O1D", "Bambu Lab Z9", true)]
    public void A_file_is_refused_only_when_both_models_are_known_and_cannot_share_files(string? modelId, string productName, bool isAllowed)
    {
        Assert.Equal(isAllowed, BambuModel.WrongModelProblem(modelId, productName) is null);
    }

    [Fact]
    public void Chosen_spools_are_the_ones_the_start_command_names()
    {
        // Filament 1 is not on the plate, so its place stays unused.
        var mapping = Applied(H2S, H2SLoaded, Plate(Filament(2, "PETG"), Filament(3, "PETG")),
            Chosen((2, new SpoolChoice("ams:2", "PETG", "FFFFFF")), (3, new SpoolChoice("ams:0", "PETG", "161616"))));

        var print = Command(H2S, mapping);

        Assert.Equal("[-1,2,0]", print.GetProperty("ams_mapping").GetRawText());
        Assert.True(print.GetProperty("use_ams").GetBoolean());
    }

    [Fact]
    public void One_AMS_spool_can_print_two_filaments()
    {
        var spool = new SpoolChoice("ams:0", "PETG", "161616");

        var print = Command(H2S, Applied(H2S, H2SLoaded, Plate(Filament(1, "PETG"), Filament(2, "PETG")), Chosen((1, spool), (2, spool))));

        // The trays Bambu Studio named to the H2S, which printed both filaments without a pause.
        Assert.Equal("[0,0]", print.GetProperty("ams_mapping").GetRawText());
    }

    [Fact]
    public void A_single_filament_can_print_from_the_external_spool()
    {
        var external = Loaded(H2SLoaded).ToSpools()!.Single(s => s.IsExternal);

        var mapping = Applied(H2S, H2SLoaded, Plate(Filament(1, external.Type)), Chosen((1, new SpoolChoice(external.Id, external.Type, external.Color))));

        Assert.False(mapping.UseAms);
        Assert.Equal(1, mapping.ExternalFilamentId);
    }

    [Fact]
    public void With_two_nozzles_an_AMS_tray_and_a_holder_can_be_chosen_together()
    {
        var mapping = Applied(H2D, H2DIdle, Plate(Filament(1, "PLA", nozzle: 0), Filament(2, "PLA", nozzle: 1)),
            Chosen((1, new SpoolChoice("ams:2", "PLA", "161616")), (2, new SpoolChoice("holder:254", "PLA", "FFFFFF"))));

        Assert.Equal([2, 254], mapping.AmsMapping);
        Assert.True(mapping is { UseAms: true, PerNozzle: true });
    }

    [Fact]
    public void With_two_nozzles_only_holders_leave_the_AMS_unused()
    {
        var mapping = Applied(H2D, H2DIdle, Plate(Filament(1, "PLA", nozzle: 0)), Chosen((1, new SpoolChoice("holder:255", "PLA"))));

        Assert.Equal([255], mapping.AmsMapping);
        Assert.False(mapping.UseAms);
    }

    [Theory]
    [InlineData("ams:0", "PETG", "161616")]
    [InlineData("ams:2", "PETG", "161616")]
    [InlineData("ams:2", "PLA", "F72323")]
    [InlineData("ams:9", "PLA", "161616")]
    public void A_spool_that_is_not_what_the_user_saw_is_refused(string id, string type, string color)
    {
        var problem = Refused(H2D, H2DIdle, Plate(Filament(1, "PLA", nozzle: 0)), Chosen((1, new SpoolChoice(id, type, color))));

        Assert.Equal("The spool chosen for the PLA filament 1 was changed or removed. Choose a spool again.", problem);
    }

    [Fact]
    public void A_spool_of_another_type_prints_only_when_it_is_chosen()
    {
        var plate = Plate(Filament(1, "TPU", nozzle: 0));
        Assert.False(BambuFilamentMatcher.TryMatch(H2D, plate, Loaded(H2DIdle), out _, out _));

        Assert.Equal([1], Applied(H2D, H2DIdle, plate, Chosen((1, new SpoolChoice("ams:1", "PETG", "161616")))).AmsMapping);
    }

    [Fact]
    public void A_spool_of_the_other_nozzle_is_refused()
    {
        var problem = Refused(H2D, H2DIdle, Plate(Filament(1, "PLA", nozzle: 1)), Chosen((1, new SpoolChoice("ams:2", "PLA", "161616"))));

        Assert.StartsWith("AMS A3 cannot feed", problem);
    }

    [Fact]
    public void A_holder_is_refused_when_its_nozzle_prints_two_filaments()
    {
        var problem = Refused(H2D, H2DIdle, Plate(Filament(1, "PLA", nozzle: 0), Filament(2, "PLA", nozzle: 0)),
            Chosen((1, new SpoolChoice("ams:2", "PLA", "161616")), (2, new SpoolChoice("holder:255", "PLA"))));

        Assert.StartsWith("External spool (right) cannot feed", problem);
    }

    [Fact]
    public void With_one_nozzle_the_external_spool_is_refused_beside_an_AMS_tray()
    {
        var external = Loaded(H2SLoaded).ToSpools()!.Single(s => s.IsExternal);

        var problem = Refused(H2S, H2SLoaded, Plate(Filament(1, "PETG"), Filament(2, "PETG")),
            Chosen((1, new SpoolChoice("ams:0", "PETG", "161616")), (2, new SpoolChoice(external.Id, external.Type, external.Color))));

        Assert.StartsWith("External spool cannot feed", problem);
    }

    [Fact]
    public void Every_filament_of_the_plate_and_no_other_needs_a_spool()
    {
        var spool = new SpoolChoice("ams:0", "PETG", "161616");

        Assert.Equal(
            "No spool was chosen for the PETG filament 2. Choose one.",
            Refused(H2S, H2SLoaded, Plate(Filament(1, "PETG"), Filament(2, "PETG")), Chosen((1, spool))));
        Assert.StartsWith(
            "A spool was chosen for a filament the plate does not use.",
            Refused(H2S, H2SLoaded, Plate(Filament(1, "PETG")), Chosen((1, spool), (2, spool))));
    }

    [Fact]
    public void A_plate_that_lists_a_filament_twice_is_refused()
    {
        var problem = Refused(H2S, H2SLoaded, Plate(Filament(1, "PETG"), Filament(1, "PETG")), Chosen((1, new SpoolChoice("ams:0", "PETG", "161616"))));

        Assert.StartsWith("The file's filament list is damaged.", problem);
    }

    [Fact]
    public void A_missing_spool_can_be_chosen_later_but_no_spool_repairs_the_file_or_the_model()
    {
        Assert.True(BambuFilamentMatcher.CanChooseSpools(H2S, Plate(Filament(1, "ABS"), Filament(2, "ABS")), Loaded(H2SLoaded)));
        Assert.True(BambuFilamentMatcher.CanChooseSpools(H2D, Plate(Filament(1, "ABS", nozzle: 1)), Loaded(H2DIdle)));
        Assert.False(BambuFilamentMatcher.CanChooseSpools(H2D, Plate(Filament(1, "ABS")), Loaded(H2DIdle)));
        Assert.False(BambuFilamentMatcher.CanChooseSpools("Bambu Lab H2C", Plate(Filament(1, "PLA", nozzle: 0)), Loaded(H2DIdle)));
        Assert.False(BambuFilamentMatcher.CanChooseSpools(H2S, Plate(Filament(1, "PETG"), Filament(1, "PETG")), Loaded(H2SLoaded)));
    }

    [Fact]
    public void Without_an_AMS_only_a_plate_with_one_filament_can_wait_for_a_spool()
    {
        var external = Loaded("""{ "vt_tray": { "id": "254", "tray_type": "PETG", "tray_color": "161616FF" } }""");

        Assert.True(BambuFilamentMatcher.CanChooseSpools(H2S, Plate(Filament(1, "PLA")), external));
        Assert.False(BambuFilamentMatcher.CanChooseSpools(H2S, Plate(Filament(1, "PLA"), Filament(2, "PLA")), external));
    }

    [Fact]
    public void Chosen_spools_do_not_start_a_model_whose_command_is_not_known()
    {
        Assert.StartsWith(
            "OctaGrid cannot start prints on this printer with two nozzles yet.",
            Refused("Bambu Lab H2C", H2DIdle, Plate(Filament(1, "PLA", nozzle: 0)), Chosen((1, new SpoolChoice("ams:2", "PLA", "161616")))));
    }

    [Fact]
    public void With_chosen_spools_only_the_files_filaments_must_be_as_shown()
    {
        var plate = Plate(Filament(1, "PLA", nozzle: 0));
        IReadOnlyList<PlateFilament> Describe(string report, BambuPlate of) => BambuFilamentMatcher.Describe(of, Loaded(report), null);
        var shown = Describe(H2DIdle, plate);

        Assert.False(BambuFilamentMatcher.IsAsShown(shown, Describe(H2DRecoloured, plate), fileOnly: false));
        Assert.True(BambuFilamentMatcher.IsAsShown(shown, Describe(H2DRecoloured, plate), fileOnly: true));
        Assert.False(BambuFilamentMatcher.IsAsShown(shown, Describe(H2DIdle, Plate(Filament(1, "PLA", nozzle: 1))), fileOnly: true));
    }

    private static IReadOnlyList<FilamentUnit> Units(params string[] reports)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        foreach (var report in reports)
        {
            mapper.Apply(Print(report));
        }

        return mapper.Snapshot().FilamentUnits;
    }

    // Recorded while the printers had no job: their gcode_state stayed FAILED throughout.
    [Theory]
    [InlineData("H2D idle", 0, 2, false)]
    [InlineData("H2D unload begins", 0, 557058, true)]
    [InlineData("H2D unloading", 265, 565522, true)]
    [InlineData("H2D unload ends", 260, 33042, true)]
    [InlineData("H2D unloaded", 0, 33042, false)]
    [InlineData("H2D loaded", 768, 33042, false)]
    [InlineData("H2S unload begins", 0, 524289, true)]
    [InlineData("H2S unload ends", 260, 1, true)]
    [InlineData("H2S unloaded", 0, 1, false)]
    public void A_filament_change_is_reported_from_its_first_report_to_its_last(string moment, int amsStatus, int extruderState, bool changing)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());

        mapper.Apply(Print("""{"gcode_state": "FAILED", "ams_status": AMS, "device": {"extruder": {"state": STATE}}}"""
            .Replace("AMS", $"{amsStatus}").Replace("STATE", $"{extruderState}")));

        Assert.True(mapper.Snapshot().IsChangingFilament == changing, moment);
    }

    [Theory]
    [InlineData("""{"ams_status": 258}""", """{"ams_status": 0}""")]
    [InlineData("""{"device": {"extruder": {"state": 524289}}}""", """{"device": {"extruder": {"state": 1}}}""")]
    public void A_filament_change_lasts_until_a_report_ends_it(string begins, string ends)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(Print("""{"gcode_state": "IDLE", "ams_status": 0, "device": {"extruder": {"state": 1}}}"""));

        Assert.True(mapper.Apply(Print(begins)));
        mapper.Apply(Print("""{"bed_temper": 30.0}"""));
        Assert.True(mapper.Snapshot().IsChangingFilament);

        Assert.True(mapper.Apply(Print(ends)));
        Assert.False(mapper.Snapshot().IsChangingFilament);
    }

    [Fact]
    public void No_filament_units_are_listed_before_a_report_describes_them()
    {
        Assert.Empty(Units());
    }

    [Fact]
    public void Each_unit_lists_every_slot_and_marks_the_empty_ones()
    {
        var units = Units(H2SLoaded);

        Assert.Equal(["AMS A", "External spool"], units.Select(u => u.Name));
        Assert.Equal([1, 2, 3, 4], units[0].Slots.Select(s => s.Number));
        Assert.Equal([true, false, true, false], units[0].Slots.Select(s => s.HasSpool));
        Assert.Equal(["PETG", null, "PETG", null], units[0].Slots.Select(s => s.Type));
        Assert.Equal(["161616", null, "FFFFFF", null], units[0].Slots.Select(s => s.Color));
    }

    [Fact]
    public void A_printer_with_two_nozzles_names_each_units_nozzle_and_lists_both_holders()
    {
        var units = Units(H2DIdle);

        Assert.Equal(["AMS A (right nozzle)", "External spool (left)", "External spool (right)"], units.Select(u => u.Name));
        Assert.Null(Assert.Single(units[2].Slots).Color);
    }

    [Fact]
    public void Several_AMS_units_are_listed_in_order()
    {
        const string two = """
            {"ams": {"ams": [{"id": "1", "tray": [{"id": "0", "tray_type": "ABS", "tray_color": "000000FF"}]}, {"id": "0", "tray": [{"id": "3", "tray_type": "PLA", "tray_color": "FF0000FF"}]}], "ams_exist_bits": "3", "tray_exist_bits": "18"}}
            """;

        var units = Units(two);

        Assert.Equal(["AMS A", "AMS B"], units.Select(u => u.Name));
        Assert.Equal("PLA", units[0].Slots[3].Type);
        Assert.Equal("ABS", units[1].Slots[0].Type);
    }

    [Fact]
    public void A_spool_whose_type_was_cleared_keeps_its_slot_occupied()
    {
        var slot = Units(H2SCleared)[0].Slots[0];

        Assert.Equal(new FilamentSlot(1, HasSpool: true) { Id = "ams:0" }, slot);
    }

    [Theory]
    [InlineData("""{"id": "0"}""")]
    [InlineData("""{"id": "0", "state": 0}""")]
    [InlineData("""{"id": "0", "state": 10}""")]
    public void An_AMS_HT_slot_is_listed_and_empties_when_its_spool_is_taken_out(string emptied)
    {
        const string loaded = """
            {"ams": {"ams": [{"id": "128", "tray": [{"id": "0", "tray_type": "PA-CF", "tray_color": "112233FF", "state": 11}]}]}}
            """;
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(Print(loaded));
        var unit = Assert.Single(mapper.Snapshot().FilamentUnits);
        Assert.Equal("AMS HT A", unit.Name);
        Assert.Equal("PA-CF", Assert.Single(unit.Slots).Type);

        var changed = mapper.Apply(Print("""{"ams": {"ams": [{"id": "128", "tray": [TRAY]}]}}""".Replace("TRAY", emptied)));

        Assert.True(changed);
        Assert.False(Assert.Single(mapper.Snapshot().FilamentUnits[0].Slots).HasSpool);
    }

    [Fact]
    public void An_AMS_HT_spool_whose_type_was_cleared_keeps_its_slot_occupied()
    {
        var units = Units("""{"ams": {"ams": [{"id": "128", "tray": [{"id": "0", "tray_type": "", "tray_color": "FFFFFF00", "state": 27}]}]}}""");

        Assert.Equal(new FilamentSlot(1, HasSpool: true), Assert.Single(Assert.Single(units).Slots));
    }

    [Fact]
    public void An_AMS_HT_is_no_longer_shown_after_a_report_without_any_unit_and_returns_when_it_is_listed_again()
    {
        const string attached = """{"ams": {"ams": [{"id": "128", "tray": [{"id": "0", "tray_type": "PLA", "state": 11}]}]}}""";
        const string none = """{"ams": {"ams": [], "ams_exist_bits": "0"}}""";

        Assert.Empty(Units(attached, none));
        Assert.Equal("AMS HT A", Assert.Single(Units(attached, none, attached)).Name);

        var tracker = new BambuAmsTracker();
        tracker.Apply(Print(attached));
        tracker.Apply(Print(none));
        Assert.True(tracker.Loaded.HasAmsHt);
    }

    // Recorded from an H2D with an AMS 2 Pro, trimmed to the fields read.
    private const string H2DWithSlotsLoaded = """
        {"ams": {"ams": [{"id": "0", "info": "1003", "humidity": "3", "humidity_raw": "29", "tray": [
            {"id": "0", "state": 0},
            {"id": "1", "state": 11, "tray_type": "PETG", "tray_color": "161616FF"},
            {"id": "2", "state": 11, "tray_type": "PLA", "tray_color": "161616FF"},
            {"id": "3", "state": 11, "tray_type": "ASA", "tray_color": "161616FF"}]}],
          "ams_exist_bits": "1", "tray_exist_bits": "e", "tray_now": "2"},
         "vir_slot": [{"id": "254", "tray_type": "PLA", "tray_color": "FFFFFFFF"},
                      {"id": "255", "tray_type": "PLA", "tray_color": "00000000"}],
         "device": {"extruder": {"info": [{"id": 0, "snow": 2}, {"id": 1, "snow": 65024}]}}}
        """;

    [Fact]
    public void The_slot_in_each_nozzle_is_marked_as_loaded()
    {
        var units = Units(H2DWithSlotsLoaded);

        Assert.Equal([false, false, true, false], units[0].Slots.Select(s => s.IsLoaded));
        Assert.True(units.Single(u => u.Name == "External spool (left)").Slots[0].IsLoaded);
        Assert.False(units.Single(u => u.Name == "External spool (right)").Slots[0].IsLoaded);
    }

    [Fact]
    public void An_unloaded_nozzle_marks_no_slot()
    {
        var units = Units(H2DWithSlotsLoaded, """{"device": {"extruder": {"info": [{"id": 1, "snow": 65279}]}}}""");

        Assert.False(units.Single(u => u.Name == "External spool (left)").Slots[0].IsLoaded);
        Assert.True(units[0].Slots[2].IsLoaded);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("254", -1)]
    [InlineData("255", -2)]
    public void A_printer_that_reports_one_tray_marks_it_as_loaded(string trayNow, int slot)
    {
        var units = Units($$$"""
            {"ams": {"ams": [{"id": "0", "tray": [{"id": "1", "tray_type": "PLA"}]}], "tray_now": "{{{trayNow}}}"},
             "vt_tray": {"tray_type": "PETG"}}
            """);

        Assert.Equal(slot == 1, units[0].Slots[1].IsLoaded);
        Assert.Equal(slot == -1, units[1].Slots[0].IsLoaded);
    }

    [Fact]
    public void A_unit_shows_the_humidity_it_measures()
    {
        var units = Units(H2DWithSlotsLoaded);

        Assert.Equal(29, units[0].Humidity);
        Assert.All(units.Skip(1), u => Assert.Null(u.Humidity));
    }

    [Fact]
    public void A_spool_just_put_in_is_shown_before_its_type_is_read()
    {
        var units = Units(
            H2DWithSlotsLoaded,
            """{"ams": {"ams": [{"id": "0", "tray": [{"id": "1", "state": 10}]}], "ams_exist_bits": "1", "tray_exist_bits": "c"}}""",
            """{"ams": {"ams": [{"id": "0", "tray": [{"id": "1", "state": 11}]}], "ams_exist_bits": "1", "tray_exist_bits": "e"}}""");

        Assert.True(units[0].Slots[1].HasSpool);
        Assert.Null(units[0].Slots[1].Type);
    }

    [Fact]
    public void A_slot_the_AMS_only_handles_is_not_marked_as_loaded()
    {
        var units = Units(H2DWithSlotsLoaded,
            """{"device": {"extruder": {"info": [{"id": 0, "snow": 1, "spre": 2, "star": 2}]}}}""");

        Assert.Equal([false, false, true, false], units[0].Slots.Select(s => s.IsLoaded));
    }

    [Theory]
    [InlineData("""{"vt_tray": {"tray_type": ""}, "ams": {"tray_now": "254"}}""")]
    [InlineData("""{"vir_slot": [{"id": "255", "tray_type": ""}], "device": {"extruder": {"info": [{"id": 0, "snow": 65280}]}}}""")]
    public void An_external_spool_without_a_type_is_shown_while_it_feeds_the_nozzle(string report)
    {
        var slot = Assert.Single(Units(report)).Slots[0];

        Assert.True(slot.HasSpool);
        Assert.True(slot.IsLoaded);
    }

    [Theory]
    [InlineData("""{"id": "1"}""")]
    [InlineData("""{"id": "1", "tray_type": ""}""")]
    public void A_slot_emptied_by_a_report_without_existence_bits_shows_empty(string tray)
    {
        var units = Units(H2DWithSlotsLoaded, $$$"""{"ams": {"ams": [{"id": "0", "tray": [{{{tray}}}]}]}}""");

        Assert.False(units[0].Slots[1].HasSpool);
    }

    // Recorded while an H2D changed from slot 3 to slot 1 during a print: the target comes first, then the new slot,
    // and "snow" reads 65535 at times afterwards.
    [Fact]
    public void The_loaded_slot_follows_a_filament_change_during_a_print()
    {
        const string slot1 = """{"ams": {"ams": [{"id": "0", "tray": [{"id": "0", "tray_type": "PLA"}]}]}}""";
        static string Nozzle(int now) =>
            $$$$"""{"device": {"extruder": {"info": [{"id": 0, "snow": {{{{now}}}}, "spre": 2, "star": 0}]}}}""";

        bool[] Loaded(params int[] now) =>
            [.. Units([H2DWithSlotsLoaded, slot1, .. now.Select(Nozzle)])[0].Slots.Select(s => s.IsLoaded)];

        Assert.Equal([false, false, true, false], Loaded(2));
        Assert.Equal([true, false, false, false], Loaded(2, 0));
        Assert.Equal([true, false, false, false], Loaded(2, 0, 65535));
    }

    [Theory]
    [InlineData(0, """{"ams": {"ams": [], "ams_exist_bits": "0"}}""")]
    [InlineData(128, """{"ams": {"ams": [], "ams_exist_bits": "0"}}""")]
    public void A_unit_that_was_removed_does_not_keep_its_humidity(int id, string removal)
    {
        var attached = $$$"""{"ams": {"ams": [{"id": "{{{id}}}", "humidity_raw": "29", "tray": []}]}}""";
        var replacement = $$$"""{"ams": {"ams": [{"id": "{{{id}}}", "tray": []}]}}""";

        Assert.Equal(29, Assert.Single(Units(attached, replacement)).Humidity);
        Assert.Null(Assert.Single(Units(attached, removal, replacement)).Humidity);
    }
}
