using System.Text;
using Microsoft.EntityFrameworkCore;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Application.Services;
using OctaGrid.Application.Validation;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Tests;

/// <summary>Exports printers to a file, reads it back and imports it, against a real (in-memory) SQLite database.</summary>
public sealed class PrinterProfileFilesServiceTests : IDisposable
{
    private const string Connector = "octagrid.bambu-mqtt";
    private const string AccessCode = "12345678";

    private static readonly ConnectorDescriptor Bambu = new(
        Connector,
        "Bambu Lab",
        "1.0.0",
        "OctaGrid",
        ConnectorCapabilities.None,
        [
            new SettingField("url", "Address"),
            new SettingField("serialNumber", "Serial number", Required: false),
            new SettingField("accessCode", "Access code", Secret: true),
        ]);

    private static readonly UserPrinterAction Preheat = new(
        Guid.Empty, "Preheat", "M104 S{material.nozzle}\nM140 S{bed}", PrinterActionDanger.High, [UniversalPrinterState.Idle, UniversalPrinterState.Paused])
    {
        Description = "Heats up",
        Icon = "fire",
        Color = "D64545",
        Parameters =
        [
            new SettingField("material", "Material", SettingFieldType.Choice, DefaultValue: "PLA", Choices: ["PLA", "PETG"]),
            new SettingField("bed", "Bed", SettingFieldType.Number, DefaultValue: "60") { Minimum = 0, Maximum = 110 },
        ],
        ChoiceValues =
        [
            new UserPrinterActionChoice("material", "PLA", new Dictionary<string, double> { ["nozzle"] = 210 }),
            new UserPrinterActionChoice("material", "PETG", new Dictionary<string, double> { ["nozzle"] = 240.5 }),
        ],
    };

    private static readonly UserPrinterAction Home = new(Guid.Empty, "Home", "G28", PrinterActionDanger.Medium, [UniversalPrinterState.Idle]);

    private readonly AgentLinkFixture _fixture = new();

    public PrinterProfileFilesServiceTests() => _fixture.Link.Connectors.Add(Bambu);

    private static CancellationToken None => CancellationToken.None;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Export_leaves_secrets_out_unless_asked_and_the_file_imports_again_with_the_secrets_entered()
    {
        var printer = await CreatePrinter("X1C");

        var withoutSecrets = await Export(new ExportPrinterProfilesRequest([printer.Id]));
        Assert.DoesNotContain(AccessCode, Encoding.UTF8.GetString(withoutSecrets));

        var file = await Read(withoutSecrets);
        var entry = Assert.Single(file.Printers);
        Assert.Equal(PrinterProfilesFile.CurrentVersion, file.Version);
        Assert.Equal(("X1C", Connector, "192.168.1.5"), (entry.Name, entry.ConnectorId, entry.Settings["url"]));
        Assert.True(entry.Secrets is null or { Count: 0 });

        var created = await Import(entry with { Name = "X1C copy", Secrets = new Dictionary<string, string> { ["accessCode"] = "87654321" } });

        var copy = Assert.Single(created);
        Assert.Equal(("X1C copy", _fixture.AgentId), (copy.Name, copy.AgentId));
        Assert.Equal(["accessCode"], copy.SecretKeys);
        await using var context = _fixture.NewContext();
        var saved = await _fixture.Secrets(context).ReadSavedAsync(copy.Id, Connector, None);
        Assert.Equal("87654321", saved.Values["accessCode"]);
    }

    [Fact]
    public async Task Export_with_secrets_writes_them_and_they_import_as_they_are()
    {
        var printer = await CreatePrinter("X1C");

        var file = await Read(await Export(new ExportPrinterProfilesRequest([printer.Id], IncludeSecrets: true)));

        var entry = Assert.Single(file.Printers);
        Assert.Equal(AccessCode, entry.Secrets!["accessCode"]);
        var copy = Assert.Single(await Import(entry with { Name = "Restored" }));
        await using var context = _fixture.NewContext();
        Assert.Equal(AccessCode, (await _fixture.Secrets(context).ReadSavedAsync(copy.Id, Connector, None)).Values["accessCode"]);
    }

    [Fact]
    public async Task Exported_actions_import_as_the_same_actions_in_the_same_order_under_new_ids()
    {
        var printer = await CreatePrinter("X1C");
        var originals = await SaveActions(printer.Id, Preheat, Home);

        var file = await Read(await Export(new ExportPrinterProfilesRequest([printer.Id], IncludeActions: true)));

        var entry = Assert.Single(file.Printers);
        Assert.All(entry.Actions!, a => Assert.Equal(Guid.Empty, a.Id));
        var copy = Assert.Single(await Import(entry with { Name = "Copy", Secrets = Entry("x").Secrets }));
        var copies = await ActionsOf(copy.Id);
        Assert.Equivalent(new[] { Preheat, Home }, copies.Select(a => a with { Id = Guid.Empty }), strict: true);
        Assert.Equal(["Preheat", "Home"], copies.Select(a => a.Name));
        Assert.Empty(copies.Select(a => a.Id).Intersect(originals.Select(a => a.Id)));
    }

    [Fact]
    public async Task Export_leaves_actions_out_unless_asked()
    {
        var printer = await CreatePrinter("X1C");
        await SaveActions(printer.Id, Home);

        var content = await Export(new ExportPrinterProfilesRequest([printer.Id]));

        Assert.DoesNotContain("G28", Encoding.UTF8.GetString(content));
        Assert.Null(Assert.Single((await Read(content)).Printers).Actions);
    }

    [Fact]
    public async Task A_file_written_before_actions_existed_still_imports()
    {
        var old = Encoding.UTF8.GetBytes(
            """{"format":"octagrid.printer-profiles","version":1,"exportedAt":"2026-01-01T00:00:00Z","printers":[{"name":"X1C","connectorId":"octagrid.bambu-mqtt","settings":{"url":"192.168.1.9"},"secrets":{"accessCode":"12345678"},"enabled":true}]}""");

        var created = Assert.Single(await Import([.. (await Read(old)).Printers]));

        Assert.Empty(await ActionsOf(created.Id));
    }

    [Fact]
    public async Task An_action_in_a_file_may_leave_out_what_is_optional()
    {
        var content = FileWithActions("""[{"name":"Home","gcode":"G28","danger":"Medium","availableStates":[1]}]""");
        var entry = Assert.Single((await Read(content)).Printers);

        var created = Assert.Single(await Import(entry with { Secrets = Entry("x").Secrets }));

        var action = Assert.Single(await ActionsOf(created.Id));
        Assert.Equal(("Home", "G28"), (action.Name, action.Gcode));
        Assert.Empty(action.Parameters);
    }

    [Theory]
    [InlineData("[null]", "custom action 1 is empty")]
    [InlineData("""[{"name":"Bad","gcode":"G1 X{x}","danger":"Low","availableStates":[1]}]""", "custom action 'Bad': {x} is not a parameter")]
    [InlineData("""[{"name":"Bad","gcode":"G28","danger":"Low","availableStates":[]}]""", "custom action 'Bad': Choose at least one printer state")]
    [InlineData("""[{"name":"Bad","gcode":"G28","danger":"Low","availableStates":[1],"parameters":[null]}]""", "custom action 'Bad': A parameter has no key")]
    [InlineData("""[{"gcode":"G28","danger":"Low","availableStates":[1]}]""", "custom action 1: Give the action a name")]
    public async Task A_file_with_an_action_that_breaks_a_rule_is_refused_by_name(string actions, string expected)
    {
        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Read(FileWithActions(actions)));

        Assert.Contains($"'X1C': {expected}", thrown.Message);
    }

    [Fact]
    public async Task An_action_without_a_danger_level_is_refused_instead_of_becoming_harmless()
    {
        await Assert.ThrowsAsync<ValidationException>(() =>
            Read(FileWithActions("""[{"name":"Heat","gcode":"M104 S300","availableStates":[1]}]""")));
    }

    [Fact]
    public async Task A_file_with_very_many_problems_reports_only_some_of_them_in_short_messages()
    {
        var gcode = string.Concat(Enumerable.Range(0, 400).Select(i => $"{{x{i}}}"));
        var action = $$"""{"name":"Bad","gcode":"{{gcode}}","danger":"Low","availableStates":[1],"parameters":[{"key":"{{new string('K', 5000)}}","label":"L"}]}""";
        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Read(FileWithActions($"[{string.Join(',', Enumerable.Repeat(action, 40))}]")));

        var messages = thrown.Failures.Values.SelectMany(m => m).ToList();
        Assert.InRange(messages.Count, 2, 21);
        Assert.All(messages, m => Assert.InRange(m.Length, 1, 400));
        Assert.Contains(messages, m => m.Contains("more problems", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Import_checks_actions_again_and_creates_nothing_when_one_is_wrong()
    {
        var thrown = await Assert.ThrowsAsync<ValidationException>(() =>
            Import(Entry("Good"), Entry("Bad") with { Actions = [Home, Home with { Gcode = "" }] }));

        Assert.Contains(thrown.Failures.Values.SelectMany(m => m), m => m.Contains("'Bad': custom action 'Home': Write the G-code", StringComparison.Ordinal));
        Assert.Equal(0, await PrinterCount());
    }

    [Fact]
    public async Task More_actions_than_a_printer_may_have_are_refused()
    {
        await Assert.ThrowsAsync<ValidationException>(() =>
            Import(Entry("X1C") with { Actions = Enumerable.Repeat(Home, Printer.MaxUserActions + 1).ToList() }));

        Assert.Equal(0, await PrinterCount());
    }

    [Fact]
    public async Task An_export_too_large_to_import_again_is_refused_and_writes_nothing()
    {
        // JSON writes '<' as six characters.
        var gcode = "G28\n;" + new string('<', UserPrinterActionRules.MaxGcodeLength - 5);
        var ids = new List<Guid>();
        await using (var context = _fixture.NewContext())
        {
            for (var size = 0; size <= PrinterProfileLimits.MaxFileBytes; size += Printer.MaxUserActions * gcode.Length * 6)
            {
                var printer = Printer.Create(_fixture.WorkspaceId, $"Printer {ids.Count}", Connector, new Dictionary<string, string>(), enabled: true);
                for (var i = 0; i < Printer.MaxUserActions; i++)
                {
                    printer.SaveUserAction(Guid.Empty, "Long", null, null, null, gcode, PrinterActionDanger.High, [UniversalPrinterState.Idle], [], []);
                }

                context.Printers.Add(printer);
                ids.Add(printer.Id);
            }

            await context.SaveChangesAsync(None);
        }

        await using var reading = _fixture.NewContext();
        using var destination = new MemoryStream();
        var thrown = await Assert.ThrowsAsync<ValidationException>(() => _fixture.ProfileFiles(reading).Export(
            _fixture.UserId, _fixture.WorkspaceId, new ExportPrinterProfilesRequest(ids, IncludeActions: true), destination, None));

        Assert.Contains("too large", thrown.Message);
        Assert.Equal(0, destination.Length);
    }

    [Fact]
    public async Task Export_of_a_printer_in_another_workspace_is_not_found()
    {
        await using var context = _fixture.NewContext();

        await Assert.ThrowsAsync<NotFoundException>(() =>
            _fixture.ProfileFiles(context).Export(_fixture.UserId, _fixture.WorkspaceId, new ExportPrinterProfilesRequest([Guid.NewGuid()]), Stream.Null, None));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""{"printers":[]}""")]
    [InlineData("""{"format":"something.else","version":1,"exportedAt":"2026-01-01T00:00:00Z","printers":[]}""")]
    [InlineData("""{"format":"octagrid.printer-profiles","version":2,"exportedAt":"2026-01-01T00:00:00Z","printers":[]}""")]
    [InlineData("""{"format":"octagrid.printer-profiles","version":1,"exportedAt":"2026-01-01T00:00:00Z","printers":[]}""")]
    [InlineData("""{"format":"octagrid.printer-profiles","version":1,"exportedAt":"2026-01-01T00:00:00Z","printers":[{"name":"","connectorId":"octagrid.bambu-mqtt","settings":{}}]}""")]
    [InlineData("""{"format":"octagrid.printer-profiles","version":1,"exportedAt":"2026-01-01T00:00:00Z","printers":[{"name":"X1C","connectorId":"bad id","settings":{}}]}""")]
    public async Task A_file_that_is_not_a_valid_profile_file_is_refused(string content)
    {
        await Assert.ThrowsAsync<ValidationException>(() => Read(Encoding.UTF8.GetBytes(content)));
    }

    [Fact]
    public async Task A_file_larger_than_the_limit_is_refused()
    {
        var huge = new byte[Validation.PrinterProfileLimits.MaxFileBytes + 1];

        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Read(huge));

        Assert.Contains("too large", thrown.Message);
    }

    [Fact]
    public async Task A_file_from_a_newer_version_says_to_update()
    {
        var newer = Encoding.UTF8.GetBytes("""{"format":"octagrid.printer-profiles","version":99,"exportedAt":"2026-01-01T00:00:00Z","printers":[]}""");

        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Read(newer));

        Assert.Contains("newer version", thrown.Message);
    }

    [Theory]
    [InlineData("Printer")]
    [InlineData(" printer ")]
    public async Task Import_refuses_a_name_already_in_the_workspace_and_creates_nothing(string name)
    {
        await CreatePrinter("Printer");

        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Import(Entry(name), Entry("Other")));

        Assert.Contains("already in the workspace", thrown.Message);
        Assert.Equal(1, await PrinterCount());
    }

    [Fact]
    public async Task Import_refuses_two_printers_with_the_same_name()
    {
        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Import(Entry("Same"), Entry("same")));

        Assert.Contains("two printers have this name", thrown.Message);
        Assert.Equal(0, await PrinterCount());
    }

    [Fact]
    public async Task Import_refuses_a_connector_the_agent_does_not_have()
    {
        var thrown = await Assert.ThrowsAsync<ValidationException>(() =>
            Import(new PrinterProfileEntry("Voron", "acme.unknown", new Dictionary<string, string>())));

        Assert.Contains("'acme.unknown' is not installed", thrown.Message);
        Assert.Equal(0, await PrinterCount());
    }

    [Theory]
    [InlineData("url", null, "Address is required")]
    [InlineData("accessCode", null, "Access code is required")]
    [InlineData("color", "red", "has no setting 'color'")]
    public async Task Import_checks_each_printer_against_its_connector(string key, string? value, string expected)
    {
        var settings = new Dictionary<string, string> { ["url"] = "192.168.1.9" };
        var secrets = new Dictionary<string, string> { ["accessCode"] = AccessCode };
        if (value is null)
        {
            settings.Remove(key);
            secrets.Remove(key);
        }
        else
        {
            settings[key] = value;
        }

        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Import(new PrinterProfileEntry("X1C", Connector, settings, secrets)));

        Assert.Contains(expected, thrown.Message);
    }

    [Fact]
    public async Task Import_names_every_problem_with_its_printer()
    {
        var thrown = await Assert.ThrowsAsync<ValidationException>(() =>
            Import(Entry("First") with { Secrets = null }, new PrinterProfileEntry("Second", "acme.unknown", new Dictionary<string, string>())));

        var messages = thrown.Failures.Values.SelectMany(m => m).ToList();
        Assert.Contains(messages, m => m.StartsWith("'First':", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.StartsWith("'Second':", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Import_into_a_workspace_with_several_agents_needs_one_chosen()
    {
        var second = _fixture.AddAgent();

        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Import(Entry("X1C")));

        Assert.Contains("Choose the agent", thrown.Message);
        Assert.Empty(_fixture.Link.Sent);

        await using var context = _fixture.NewContext();
        var created = await _fixture.ProfileFiles(context).Import(_fixture.UserId, _fixture.WorkspaceId, new ImportPrinterProfilesRequest([Entry("X1C")], second), None);
        Assert.Equal(second, Assert.Single(created).AgentId);
    }

    [Fact]
    public async Task Import_fails_when_the_agent_cannot_describe_its_connectors()
    {
        _fixture.Link.Unreachable.Add(_fixture.AgentId);

        await Assert.ThrowsAsync<AgentUnavailableException>(() => Import(Entry("X1C")));

        Assert.Equal(0, await PrinterCount());
    }

    private static PrinterProfileEntry Entry(string name) =>
        new(name, Connector, new Dictionary<string, string> { ["url"] = "192.168.1.9" }, new Dictionary<string, string> { ["accessCode"] = AccessCode });

    private static byte[] FileWithActions(string actions) => Encoding.UTF8.GetBytes(
        $$"""{"format":"octagrid.printer-profiles","version":1,"exportedAt":"2026-01-01T00:00:00Z","printers":[{"name":"X1C","connectorId":"octagrid.bambu-mqtt","settings":{"url":"192.168.1.9"},"actions":{{actions}}}]}""");

    private async Task<IReadOnlyList<UserPrinterAction>> SaveActions(Guid printerId, params UserPrinterAction[] actions)
    {
        var saved = new List<UserPrinterAction>();
        foreach (var action in actions)
        {
            await using var context = _fixture.NewContext();
            saved.Add(await new PrinterActionSettingsService(context, TestAccess.For(context), _fixture.Link).Save(_fixture.UserId, printerId, action, None));
        }

        return saved;
    }

    private async Task<IReadOnlyList<UserPrinterAction>> ActionsOf(Guid printerId)
    {
        await using var context = _fixture.NewContext();
        return await new PrinterActionSettingsService(context, TestAccess.For(context), _fixture.Link).List(_fixture.UserId, printerId, None);
    }

    private async Task<PrinterResponse> CreatePrinter(string name)
    {
        await using var context = _fixture.NewContext();
        return await _fixture.Printers(context).Create(
            _fixture.UserId,
            _fixture.WorkspaceId,
            new CreatePrinterRequest(name, Connector, new Dictionary<string, string> { ["url"] = "192.168.1.5" }, new Dictionary<string, string> { ["accessCode"] = AccessCode }),
            None);
    }

    private async Task<byte[]> Export(ExportPrinterProfilesRequest request)
    {
        await using var context = _fixture.NewContext();
        using var destination = new MemoryStream();
        await _fixture.ProfileFiles(context).Export(_fixture.UserId, _fixture.WorkspaceId, request, destination, None);
        return destination.ToArray();
    }

    private async Task<PrinterProfilesFile> Read(byte[] content)
    {
        await using var context = _fixture.NewContext();
        return await _fixture.ProfileFiles(context).ReadFile(_fixture.UserId, _fixture.WorkspaceId, new MemoryStream(content), None);
    }

    private async Task<IReadOnlyList<PrinterResponse>> Import(params PrinterProfileEntry[] entries)
    {
        await using var context = _fixture.NewContext();
        return await _fixture.ProfileFiles(context).Import(_fixture.UserId, _fixture.WorkspaceId, new ImportPrinterProfilesRequest(entries), None);
    }

    private async Task<int> PrinterCount()
    {
        await using var context = _fixture.NewContext();
        return await context.Printers.CountAsync(None);
    }
}
