using OctaGrid.Agent.Core.Events;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Agent.Core.Tests;

public class PrinterTelemetrySanitizerTests
{
    private static readonly Guid Printer = Guid.NewGuid();

    private static PrinterCondition Condition(string code, string message, PrinterSeverity severity = PrinterSeverity.Error) =>
        new(code, severity, message);

    private static TemperatureSensor Sensor(string id, double? current = 20, TemperatureRole role = TemperatureRole.Other) =>
        new(id, role, current);

    [Fact]
    public void A_snapshot_without_conditions_tools_or_temperatures_is_returned_as_it_is()
    {
        var sanitizer = new PrinterTelemetrySanitizer();
        var snapshot = new PrinterTelemetry(Printer) { State = UniversalPrinterState.Idle };

        Assert.Same(snapshot, sanitizer.Sanitize(snapshot));
    }

    [Fact]
    public void Conditions_that_fit_are_kept_as_they_are()
    {
        var sanitizer = new PrinterTelemetrySanitizer();
        PrinterCondition[] conditions = [Condition("a", "Fine"), Condition("b", "Also fine")];

        Assert.Equal(conditions, sanitizer.Sanitize(new PrinterTelemetry(Printer) { Conditions = conditions }).Conditions);
    }

    [Theory]
    [InlineData("192.168.1.109", true)]
    [InlineData("192.168.1.109\n", false)]
    public void A_suggested_address_is_kept_only_when_it_is_usable(string address, bool kept)
    {
        var condition = Condition("connection.address_changed", "Moved") with { SuggestedAddress = address };

        var cleaned = Assert.Single(new PrinterTelemetrySanitizer().Sanitize(new PrinterTelemetry(Printer) { Conditions = [condition] }).Conditions);

        Assert.Equal(kept ? address : null, cleaned.SuggestedAddress);
    }

    [Fact]
    public void Conditions_are_trimmed_cut_and_deduplicated_keeping_the_most_serious()
    {
        var sanitizer = new PrinterTelemetrySanitizer(new PrinterTelemetryLimits(MaxCodeLength: 6, MaxMessageLength: 40));
        var snapshot = new PrinterTelemetry(Printer)
        {
            Conditions =
            [
                Condition(" filament.low ", "  Low  ", PrinterSeverity.Warning),
                Condition("filament.low", "Low (again)", PrinterSeverity.Error),
                Condition("abcdefghij", "x"),
                Condition("  ", "no code"),
            ]
        };

        var cleaned = sanitizer.Sanitize(snapshot).Conditions;

        Assert.Equal(["filam…", "abcde…"], cleaned.Select(c => c.Code));
        Assert.Equal("Low (again)", cleaned[0].Message);
    }

    [Theory]
    [InlineData(128, false, true)]
    [InlineData(129, false, false)]
    [InlineData(10, true, false)]
    public void An_identity_to_trust_is_kept_whole_or_dropped(int length, bool hasControl, bool kept)
    {
        var identity = new string('A', length - 1) + "B";
        identity = hasControl ? identity.Insert(1, "\n") : identity;
        var condition = Condition("certificate.changed", "Changed") with { IdentityToTrust = identity };

        var cleaned = Assert.Single(new PrinterTelemetrySanitizer().Sanitize(new PrinterTelemetry(Printer) { Conditions = [condition] }).Conditions);

        Assert.Equal(kept ? identity : null, cleaned.IdentityToTrust);
    }

    [Fact]
    public void The_lists_are_copied_so_a_connector_that_changes_its_list_after_sending_cannot_change_what_was_sent()
    {
        var sanitizer = new PrinterTelemetrySanitizer();
        List<TemperatureSensor> sensors = [Sensor("nozzle", 200)];
        List<PrinterTool> tools = [new PrinterTool("t0", 0)];

        var sent = sanitizer.Sanitize(new PrinterTelemetry(Printer) { Tools = tools, Temperatures = sensors });
        sensors[0] = Sensor("nozzle", 999);
        sensors.Add(Sensor("other"));
        tools.Clear();

        Assert.Equal(200, Assert.Single(sent.Temperatures).Current);
        Assert.Single(sent.Tools);
    }

    [Fact]
    public void Clean_conditions_are_copied_too_so_a_connector_that_clears_its_list_cannot_change_what_was_sent()
    {
        var sanitizer = new PrinterTelemetrySanitizer();
        List<PrinterCondition> conditions = [Condition("filament.low", "Low")];

        var sent = sanitizer.Sanitize(new PrinterTelemetry(Printer) { Conditions = conditions });
        conditions.Clear();

        Assert.Equal("filament.low", Assert.Single(sent.Conditions).Code);
    }

    [Fact]
    public void Sensors_that_cannot_be_used_or_repeat_an_id_are_dropped()
    {
        var sanitizer = new PrinterTelemetrySanitizer(new PrinterTelemetryLimits(MaxIdLength: 8));

        var cleaned = sanitizer.Sanitize(new PrinterTelemetry(Printer)
        {
            Temperatures =
            [
                Sensor("bed", 60),
                Sensor("bed", 70),
                Sensor("  "),
                Sensor(" padded"),
                Sensor("much-too-long"),
                null!,
                Sensor("chamber"),
            ]
        }).Temperatures;

        Assert.Equal(["bed", "chamber"], cleaned.Select(s => s.Id));
        Assert.Equal(60, cleaned[0].Current);
    }

    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, null)]
    [InlineData(1, 1)]
    [InlineData(500, 500)]
    [InlineData(501, null)]
    public void A_highest_target_outside_1_to_500_is_cleared(int reported, int? kept)
    {
        var sensor = Assert.Single(new PrinterTelemetrySanitizer().Sanitize(new PrinterTelemetry(Printer)
        {
            Temperatures = [Sensor("nozzle") with { MaxTarget = reported }]
        }).Temperatures);

        Assert.Equal(kept, sensor.MaxTarget);
    }

    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, 0)]
    [InlineData(500, 500)]
    [InlineData(501, null)]
    public void A_lowest_extrusion_temperature_outside_0_to_500_is_cleared(int reported, int? kept)
    {
        var sensor = Assert.Single(new PrinterTelemetrySanitizer().Sanitize(new PrinterTelemetry(Printer)
        {
            Temperatures = [Sensor("nozzle") with { MinExtrudeTemperature = reported }]
        }).Temperatures);

        Assert.Equal(kept, sensor.MinExtrudeTemperature);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void A_value_that_is_not_a_finite_number_becomes_unknown_but_the_sensor_stays(double value)
    {
        var sanitizer = new PrinterTelemetrySanitizer();

        var sensor = Assert.Single(sanitizer.Sanitize(new PrinterTelemetry(Printer)
        {
            Temperatures = [new TemperatureSensor("nozzle", TemperatureRole.Nozzle, value) { Target = value }]
        }).Temperatures);

        Assert.Null(sensor.Current);
        Assert.Null(sensor.Target);
    }

    [Fact]
    public void An_unknown_role_becomes_other_and_names_are_trimmed_and_cut()
    {
        var sanitizer = new PrinterTelemetrySanitizer(new PrinterTelemetryLimits(MaxNameLength: 5));

        var cleaned = sanitizer.Sanitize(new PrinterTelemetry(Printer)
        {
            Temperatures =
            [
                new TemperatureSensor("a", (TemperatureRole)999, 20) { Name = "  Chamber top  " },
                new TemperatureSensor("b", TemperatureRole.Board, 20) { Name = "   " },
            ]
        }).Temperatures;

        Assert.Equal(TemperatureRole.Other, cleaned[0].Role);
        Assert.Equal("Cham…", cleaned[0].Name);
        Assert.Equal(TemperatureRole.Board, cleaned[1].Role);
        Assert.Null(cleaned[1].Name);
    }

    [Fact]
    public void Tools_that_repeat_an_id_or_index_are_dropped_and_every_active_tool_stays_active()
    {
        var sanitizer = new PrinterTelemetrySanitizer();

        var tools = sanitizer.Sanitize(new PrinterTelemetry(Printer)
        {
            Tools =
            [
                new PrinterTool("t0", 0) { IsActive = true, NozzleDiameter = 0.4 },
                new PrinterTool("t0", 5),
                new PrinterTool("t1", 0),
                new PrinterTool("t2", -1),
                new PrinterTool("t3", 3) { IsActive = true, NozzleDiameter = double.NaN },
                new PrinterTool("t4", 4) { NozzleDiameter = -0.4 },
            ]
        }).Tools;

        Assert.Equal(["t0", "t3", "t4"], tools.Select(t => t.Id));
        Assert.Equal([true, true, false], tools.Select(t => t.IsActive));
        Assert.Equal([0.4, null, null], tools.Select(t => t.NozzleDiameter));
    }

    [Fact]
    public void A_sensor_tool_id_that_matches_no_kept_tool_is_cleared()
    {
        var sanitizer = new PrinterTelemetrySanitizer();

        var sensors = sanitizer.Sanitize(new PrinterTelemetry(Printer)
        {
            Tools = [new PrinterTool("t0", 0), new PrinterTool("t0", 1)],
            Temperatures =
            [
                new TemperatureSensor("n0", TemperatureRole.Nozzle, 200) { ToolId = "t0" },
                new TemperatureSensor("n1", TemperatureRole.Nozzle, 200) { ToolId = "t1" },
            ]
        }).Temperatures;

        Assert.Equal(["t0", null], sensors.Select(s => s.ToolId));
    }

    [Fact]
    public void Only_the_first_tools_and_sensors_up_to_the_limits_are_kept()
    {
        var sanitizer = new PrinterTelemetrySanitizer(new PrinterTelemetryLimits(MaxTools: 2, MaxTemperatures: 3));

        var cleaned = sanitizer.Sanitize(new PrinterTelemetry(Printer)
        {
            Tools = [.. Enumerable.Range(0, 5).Select(i => new PrinterTool($"t{i}", i))],
            Temperatures = [.. Enumerable.Range(0, 100).Select(i => Sensor($"s{i}"))],
        });

        Assert.Equal(["t0", "t1"], cleaned.Tools.Select(t => t.Id));
        Assert.Equal(["s0", "s1", "s2"], cleaned.Temperatures.Select(s => s.Id));
    }

    [Fact]
    public void Missing_lists_from_an_extension_become_empty()
    {
        var sanitizer = new PrinterTelemetrySanitizer();

        var cleaned = sanitizer.Sanitize(new PrinterTelemetry(Printer) { Conditions = null!, Tools = null!, Temperatures = null! });

        Assert.Empty(cleaned.Conditions);
        Assert.Empty(cleaned.Tools);
        Assert.Empty(cleaned.Temperatures);
    }

    [Fact]
    public void A_spool_the_connector_adds_to_an_empty_list_after_sending_does_not_change_what_was_sent()
    {
        var spools = new List<PrinterSpool>();
        var sent = new PrinterTelemetrySanitizer().Sanitize(new PrinterTelemetry(Printer) { Spools = spools });

        spools.Add(new PrinterSpool("ams:0", "PLA"));

        Assert.Empty(sent.Spools!);
    }

    [Fact]
    public void Spools_that_cannot_be_used_or_repeat_an_id_are_dropped_and_the_rest_is_cleaned()
    {
        var sanitizer = new PrinterTelemetrySanitizer(new PrinterTelemetryLimits(MaxSpools: 3, MaxIdLength: 8, MaxNameLength: 5));
        List<string> tools = ["extruder", "a tool id too long"];

        var cleaned = sanitizer.Sanitize(new PrinterTelemetry(Printer)
        {
            Spools =
            [
                null!,
                new PrinterSpool("", "PLA"),
                new PrinterSpool("too long id", "PLA"),
                new PrinterSpool("no type", null!),
                new PrinterSpool("a", "PLA", "FFFFFF") { Label = " AMS A1 ", ToolIds = tools },
                new PrinterSpool("a", "PETG"),
                new PrinterSpool("b", "PLA", "red"),
                new PrinterSpool("c", "PLA") { ToolIds = [] },
                new PrinterSpool("d", "PLA"),
            ]
        }).Spools!;
        tools.Clear();

        Assert.Equal(["a", "b", "c"], cleaned.Select(s => s.Id));
        Assert.Equal(["FFFFFF", null, null], cleaned.Select(s => s.Color));
        Assert.Equal("AMS…", cleaned[0].Label![..3] + cleaned[0].Label![^1]);
        Assert.Equal(["extruder"], cleaned[0].ToolIds);
        Assert.Null(cleaned[1].ToolIds);
        Assert.Empty(cleaned[2].ToolIds!);
    }

    [Fact]
    public void A_spool_whose_type_is_not_set_is_kept()
    {
        var spool = new PrinterSpool("ams:0", string.Empty);

        Assert.Equal([spool], new PrinterTelemetrySanitizer().Sanitize(new PrinterTelemetry(Printer) { Spools = [spool] }).Spools!);
    }

    [Fact]
    public void Unknown_spools_stay_unknown_and_none_stays_none()
    {
        var sanitizer = new PrinterTelemetrySanitizer();
        var condition = new PrinterCondition("a", PrinterSeverity.Info, "b");

        Assert.Null(sanitizer.Sanitize(new PrinterTelemetry(Printer) { Conditions = [condition] }).Spools);
        Assert.Empty(sanitizer.Sanitize(new PrinterTelemetry(Printer) { Conditions = [condition], Spools = [] }).Spools!);
    }

    [Fact]
    public void Filament_units_that_cannot_be_used_are_dropped_and_the_rest_is_cleaned_and_bounded()
    {
        var sanitizer = new PrinterTelemetrySanitizer(
            new PrinterTelemetryLimits(MaxFilamentUnits: 2, MaxSlotsPerUnit: 2, MaxNameLength: 5));
        List<FilamentSlot> slots =
        [
            null!,
            new FilamentSlot(0, true),
            new FilamentSlot(1, true) { Type = " PETG-CF ", Color = "red" },
            new FilamentSlot(2, true) { Type = "PLA", Color = "FFFFFF" },
            new FilamentSlot(3, false),
        ];

        var cleaned = sanitizer.Sanitize(new PrinterTelemetry(Printer)
        {
            FilamentUnits =
            [
                null!,
                new FilamentUnit(" ", []),
                new FilamentUnit("AMS", null!),
                new FilamentUnit("AMS A long", slots),
                new FilamentUnit("B", []),
                new FilamentUnit("C", []),
            ]
        }).FilamentUnits;
        slots.Clear();

        Assert.Equal(["AMS …", "B"], cleaned.Select(u => u.Name));
        Assert.Equal(
            [new FilamentSlot(1, true) { Type = "PETG…" }, new FilamentSlot(2, true) { Type = "PLA", Color = "FFFFFF" }],
            cleaned[0].Slots);
    }

    [Fact]
    public void A_slot_id_that_is_missing_too_long_or_repeated_is_cleared_and_the_slot_stays()
    {
        var telemetry = new PrinterTelemetry(Printer)
        {
            FilamentUnits =
            [
                new FilamentUnit("A", [new FilamentSlot(1, true) { Id = "ams:0" }, new FilamentSlot(2, true) { Id = " " }, new FilamentSlot(3, true) { Id = new string('x', 65) }]),
                new FilamentUnit("B", [new FilamentSlot(1, true) { Id = "ams:0" }, new FilamentSlot(2, true) { Id = "AMS:0" }]),
            ],
        };

        var cleaned = new PrinterTelemetrySanitizer().Sanitize(telemetry);

        Assert.Equal(["ams:0", null, null, null, "AMS:0"], cleaned.FilamentUnits.SelectMany(u => u.Slots).Select(s => s.Id));
    }

    [Theory]
    [InlineData("PLA", "161616", true)]
    [InlineData(null, null, true)]
    [InlineData("PLA ", "161616", false)]
    [InlineData("A type that is too long", "161616", false)]
    [InlineData("PLA", "161616FF", false)]
    public void A_slot_whose_type_or_colour_had_to_be_cleaned_cannot_be_edited(string? type, string? color, bool editable)
    {
        var slot = new FilamentSlot(1, true) { Id = "ams:0", Type = type, Color = color };
        var sanitizer = new PrinterTelemetrySanitizer(new PrinterTelemetryLimits(MaxNameLength: 10));

        var cleaned = sanitizer.Sanitize(new PrinterTelemetry(Printer) { FilamentUnits = [new FilamentUnit("A", [slot])] });

        Assert.Equal(editable ? "ams:0" : null, Assert.Single(cleaned.FilamentUnits[0].Slots).Id);
    }

    [Theory]
    [InlineData(29, 29)]
    [InlineData(0, null)]
    [InlineData(101, null)]
    public void A_filament_unit_keeps_only_a_percentage_as_its_humidity(int reported, int? expected)
    {
        var telemetry = new PrinterTelemetry(Printer) { FilamentUnits = [new FilamentUnit("AMS A", []) { Humidity = reported }] };

        var cleaned = new PrinterTelemetrySanitizer().Sanitize(telemetry);

        Assert.Equal(expected, Assert.Single(cleaned.FilamentUnits).Humidity);
    }
}
