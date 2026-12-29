using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Services;
using OctaGrid.Data;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Printers;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Application.Tests;

/// <summary>
/// Any client can call the services once there is a server, so a value the app itself would never send is refused before
/// it is saved or reaches an agent.
/// </summary>
public sealed class InputValidationTests : IDisposable
{
    private const string Connector = "octagrid.bambu-mqtt";

    private static readonly IReadOnlyDictionary<string, string> Url = new Dictionary<string, string> { ["url"] = "192.168.1.5" };
    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();

    /// <summary>Every call that names a file a printer already has.</summary>
    private static readonly Dictionary<string, Func<PrinterCommandsService, Guid, Guid, string, Task>> FileCalls = new()
    {
        ["delete"] = (s, u, p, name) => s.DeleteFile(u, p, name, CancellationToken.None),
        ["download"] = async (s, u, p, name) => await (await s.OpenFile(u, p, name, CancellationToken.None)).DisposeAsync(),
        ["details"] = (s, u, p, name) => s.GetFileDetails(u, p, ["a.gcode", name], CancellationToken.None),
        ["thumbnail"] = (s, u, p, name) => s.GetThumbnail(u, p, name, CancellationToken.None),
        ["plan"] = (s, u, p, name) => s.GetPrintStartPlan(u, p, name, CancellationToken.None),
        ["start"] = (s, u, p, name) => s.StartPrint(u, p, name, null, CancellationToken.None),
    };

    private readonly AgentLinkFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    public static TheoryData<string, string?> RefusedFileNames()
    {
        var cases = new TheoryData<string, string?>();
        foreach (var call in FileCalls.Keys.Append("upload"))
        {
            foreach (var name in new[] { null, "", "  ", "..", "../printer.cfg", "a/../../printer.cfg", "a\\..\\printer.cfg", "a\nb.gcode", new string('a', 1025) })
            {
                cases.Add(call, name);
            }
        }

        // A new file is stored under its own name, never in a folder the client chooses.
        cases.Add("upload", "folder/a.gcode");
        cases.Add("upload", "folder\\a.gcode");
        cases.Add("upload", ".");
        return cases;
    }

    public static TheoryData<string, string> AcceptedFileNames()
    {
        var cases = new TheoryData<string, string>();
        foreach (var call in FileCalls.Keys)
        {
            // Klipper lists files in folders by their path, and some printers report the file they print with a leading slash.
            foreach (var name in new[] { "a.gcode", "folder/a.gcode", "/cache/a.3mf", "v1..2 (copy).gcode", "Деталь.gcode", new string('a', 1024) })
            {
                cases.Add(call, name);
            }
        }

        cases.Add("upload", "v1..2 (copy).gcode");
        return cases;
    }

    [Theory]
    [MemberData(nameof(RefusedFileNames))]
    public async Task A_file_name_that_is_not_one_never_reaches_the_agent(string call, string? name)
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();

        await Assert.ThrowsAsync<ValidationException>(() => Call(call, Commands(context), printer.Id, name!));

        Assert.Empty(_fixture.Link.Sent);
    }

    [Theory]
    [MemberData(nameof(AcceptedFileNames))]
    public async Task A_file_a_printer_can_have_is_asked_for_by_its_name(string call, string name)
    {
        var printer = await _fixture.CreatePrinter();
        _fixture.Link.Downloadable[name] = [1];
        await using var context = _fixture.NewContext();

        await Call(call, Commands(context), printer.Id, name);

        Assert.Contains(_fixture.Link.Sent, s => NameIn(s.Request) == name);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(null, -1)]
    [InlineData(null, 501)]
    [InlineData(null, int.MaxValue)]
    [InlineData(-1L, 100)]
    public async Task A_log_page_out_of_bounds_is_refused(long? after, int limit)
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        var service = Commands(context);

        await Assert.ThrowsAsync<ValidationException>(() => service.GetConsole(_fixture.UserId, printer.Id, after, limit, CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() => service.GetEvents(_fixture.UserId, printer.Id, after, limit, CancellationToken.None));

        Assert.Empty(_fixture.Link.Sent);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("M105\nM112")]
    public async Task A_console_command_that_is_not_one_line_never_reaches_the_agent(string? command)
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();

        await Assert.ThrowsAsync<ValidationException>(() => Commands(context).SendConsoleCommand(_fixture.UserId, printer.Id, command!, CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() =>
            Commands(context).SendConsoleCommand(_fixture.UserId, printer.Id, new string('x', ConsoleCommandRules.MaxLength + 1), CancellationToken.None));

        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task Missing_values_in_an_action_run_or_start_choices_are_refused()
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        var service = Commands(context);

        await Assert.ThrowsAsync<ValidationException>(() => service.RunAction(_fixture.UserId, printer.Id, null!, CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() => service.RunAction(_fixture.UserId, printer.Id, new PrinterActionRun("light", null!), CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() => service.StartPrint(
            _fixture.UserId, printer.Id, "a.gcode", new PrintStartChoices(1, new Dictionary<string, string> { ["timelapse"] = null! }), CancellationToken.None));
        foreach (var filament in new[] { new PlateFilament("PLA") { SpoolId = new string('a', 5000) }, new PlateFilament("PLA") { ToolId = new string('a', 5000) } })
        {
            await Assert.ThrowsAsync<ValidationException>(() => service.StartPrint(
                _fixture.UserId, printer.Id, "a.gcode", new PrintStartChoices { ShownFilaments = [filament] }, CancellationToken.None));
        }

        foreach (var (number, spool) in new (int, SpoolChoice?)[]
                 {
                     (0, new("ams:0", "PLA")), (1001, new("ams:0", "PLA")), (1, null), (1, new("", "PLA")), (1, new(new string('a', 65), "PLA")), (1, new("ams:0", null!)),
                 })
        {
            await Assert.ThrowsAsync<ValidationException>(() => service.StartPrint(
                _fixture.UserId, printer.Id, "a.gcode", new PrintStartChoices { Spools = new Dictionary<int, SpoolChoice> { [number] = spool! } }, CancellationToken.None));
        }

        Assert.Empty(_fixture.Link.Sent);
    }

    public static TheoryData<string, int, int, int> RefusedConnections() => new()
    {
        { "not an id", 1, 5, 10 },
        { "acme." + new string('a', 100), 1, 5, 10 },
        { Connector, 129, 5, 10 },
        { Connector, 1, 101, 10 },
        { Connector, 1, 5, 4097 },
    };

    [Theory]
    [MemberData(nameof(RefusedConnections))]
    public async Task Connection_settings_out_of_bounds_are_not_tested(string connectorId, int count, int keyLength, int valueLength)
    {
        await using var context = _fixture.NewContext();

        await Assert.ThrowsAsync<ValidationException>(() => Commands(context).TestConnection(
            _fixture.UserId, _fixture.WorkspaceId, connectorId, Values(count, keyLength, valueLength), null, _fixture.AgentId, CancellationToken.None));

        Assert.Empty(_fixture.Link.Sent);
    }

    [Theory]
    [InlineData(65, 5, 10)]
    [InlineData(1, 101, 10)]
    [InlineData(1, 5, 4097)]
    public async Task Printer_settings_and_secrets_have_the_bounds_an_import_has(int count, int keyLength, int valueLength)
    {
        var printer = await _fixture.CreatePrinter();
        var tooMuch = Values(count, keyLength, valueLength);
        await using var context = _fixture.NewContext();
        var service = _fixture.Printers(context);

        await Assert.ThrowsAsync<ValidationException>(() => service.Create(_fixture.UserId, _fixture.WorkspaceId, new CreatePrinterRequest("New", Connector, tooMuch, None), CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() => service.Create(_fixture.UserId, _fixture.WorkspaceId, new CreatePrinterRequest("New", Connector, Url, tooMuch), CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() => service.Update(_fixture.UserId, printer.Id, new UpdatePrinterRequest("New", Connector, tooMuch, null, printer.Version), CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() => service.Update(_fixture.UserId, printer.Id, new UpdatePrinterRequest("New", Connector, Url, tooMuch, printer.Version), CancellationToken.None));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(101)]
    public async Task A_name_that_is_empty_or_longer_than_the_database_keeps_is_refused(object? value)
    {
        var name = value is int length ? new string('a', length) : (string?)value;
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();
        var access = TestAccess.For(context);
        var printers = _fixture.Printers(context);
        var agents = new AgentsService(context, access, _fixture.Link);
        var workspaces = new WorkspacesService(context, access);
        var user = _fixture.UserId;
        var workspace = _fixture.WorkspaceId;

        await Assert.ThrowsAsync<ValidationException>(() => printers.Create(user, workspace, new CreatePrinterRequest(name!, Connector, Url, None), CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() => printers.Update(user, printer.Id, new UpdatePrinterRequest(name, Connector, Url, null, printer.Version), CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() => printers.UpdateIdentity(user, printer.Id, new UpdatePrinterIdentityRequest(name), CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() => agents.Create(user, workspace, new CreateAgentRequest(name!), CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() => agents.Update(user, _fixture.AgentId, new UpdateAgentRequest(name!), CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() => workspaces.Create(user, new CreateWorkspaceRequest(name!), CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() => workspaces.Update(user, workspace, new UpdateWorkspaceRequest(name!), CancellationToken.None));
    }

    [Fact]
    public async Task The_longest_values_that_are_allowed_are_saved()
    {
        var name = new string('a', 100);
        var most = Values(64, 100, 4096);
        await using var context = _fixture.NewContext();
        var access = TestAccess.For(context);

        var printer = await _fixture.Printers(context).Create(_fixture.UserId, _fixture.WorkspaceId, new CreatePrinterRequest(name, Connector, most, most), CancellationToken.None);
        var agent = await new AgentsService(context, access, _fixture.Link).Create(_fixture.UserId, _fixture.WorkspaceId, new CreateAgentRequest(name), CancellationToken.None);
        var workspace = await new WorkspacesService(context, access).Create(_fixture.UserId, new CreateWorkspaceRequest(name), CancellationToken.None);

        Assert.Equal(name, printer.Name);
        Assert.Equal(64, printer.Settings.Count);
        Assert.Equal(name, agent.Name);
        Assert.Equal(name, workspace.Name);
    }

    [Fact]
    public async Task A_user_who_may_not_rename_an_agent_is_refused_before_the_name_is_checked()
    {
        var reader = _fixture.AddMember(Data.Models.Role.Reader);
        await using var context = _fixture.NewContext();
        var agents = new AgentsService(context, TestAccess.For(context), _fixture.Link);

        await Assert.ThrowsAsync<ForbiddenException>(() => agents.Update(reader, _fixture.AgentId, new UpdateAgentRequest(string.Empty), CancellationToken.None));
    }

    [Fact]
    public async Task An_update_removes_a_saved_secret_with_an_empty_value()
    {
        var printer = await _fixture.CreatePrinter();
        await using var context = _fixture.NewContext();

        var updated = await _fixture.Printers(context).Update(
            _fixture.UserId, printer.Id, new UpdatePrinterRequest("Printer", Connector, Url, new Dictionary<string, string> { ["apiKey"] = string.Empty }, printer.Version), CancellationToken.None);

        Assert.Empty(updated.SecretKeys!);
    }

    private Task Call(string call, PrinterCommandsService service, Guid printerId, string name) =>
        call == "upload"
            ? service.UploadFile(_fixture.UserId, printerId, new MemoryStream([1, 2, 3]), name, overwrite: true, CancellationToken.None)
            : FileCalls[call](service, _fixture.UserId, printerId, name);

    private PrinterCommandsService Commands(OctaGridContext context) =>
        new(TestAccess.For(context), AgentLinkFixture.Routing(context), _fixture.Secrets(context), _fixture.Link, _fixture.Connectors, new PrintStartRecords(context));

    private static string? NameIn(object request) => request switch
    {
        DeletePrinterFileRequest r => r.FileName,
        DownloadPrinterFileRequest r => r.FileName,
        GetPrinterFileDetailsRequest r => r.FileNames[1],
        GetPrintThumbnailRequest r => r.FileName,
        GetPrintStartPlanRequest r => r.FileName,
        StartPrintRequest r => r.FileName,
        StorePrinterFileRequest r => r.FileName,
        _ => null,
    };

    private static Dictionary<string, string> Values(int count, int keyLength, int valueLength) =>
        Enumerable.Range(0, count).ToDictionary(i => $"{i}".PadLeft(keyLength, 'k'), _ => new string('v', valueLength));
}
