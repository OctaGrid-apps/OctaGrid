using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Services;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;

namespace OctaGrid.Application.Tests;

public sealed class PrinterCommandsServiceTests : IDisposable
{
    private readonly AgentLinkFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private PrinterCommandsService NewService(OctaGridContext context) =>
        new(TestAccess.For(context), AgentLinkFixture.Routing(context), _fixture.Secrets(context), _fixture.Link, _fixture.Connectors, new PrintStartRecords(context));

    [Fact]
    public async Task A_command_goes_to_the_printers_agent()
    {
        var printer = await _fixture.CreatePrinter();

        await using var context = _fixture.NewContext();
        await NewService(context).StartPrint(_fixture.UserId, printer.Id, "benchy.gcode", null, CancellationToken.None);

        var (agentId, request) = Assert.Single(_fixture.Link.Sent);
        Assert.Equal(_fixture.AgentId, agentId);
        Assert.Equal(new StartPrintRequest(printer.Id, "benchy.gcode"), request);
    }

    [Fact]
    public async Task Watching_a_camera_asks_its_agent_for_one_picture_after_another_as_they_are_read()
    {
        var printer = await _fixture.CreatePrinter();
        IAsyncEnumerable<byte[]> pictures;
        await using (var context = _fixture.NewContext())
        {
            pictures = await NewService(context).WatchCamera(_fixture.UserId, printer.Id, CancellationToken.None);
        }

        Assert.Empty(_fixture.Link.Sent);
        Assert.Equal([1, 2, 3], await pictures.Take(3).Select(p => (int)p[0]).ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(
            [new GetCameraFrameRequest(printer.Id, null), new GetCameraFrameRequest(printer.Id, 1), new GetCameraFrameRequest(printer.Id, 2)],
            _fixture.Link.Sent.Select(s => s.Request));
        Assert.All(_fixture.Link.Sent, s => Assert.Equal(_fixture.AgentId, s.AgentId));
    }

    [Theory]
    [InlineData(Role.Operator, PrinterActionDanger.Medium)]
    [InlineData(Role.Admin, PrinterActionDanger.High)]
    [InlineData(Role.Owner, PrinterActionDanger.High)]
    public async Task An_action_run_tells_the_agent_the_most_dangerous_action_the_user_may_run(Role role, PrinterActionDanger expected)
    {
        var printer = await _fixture.CreatePrinter();
        var userId = _fixture.AddMember(role);
        var run = new PrinterActionRun("light", new Dictionary<string, string>(), On: true) { ConfirmedRevision = "v1:" + new string('A', 64) };

        await using var context = _fixture.NewContext();
        await NewService(context).RunAction(userId, printer.Id, run, CancellationToken.None);

        var (agentId, request) = Assert.Single(_fixture.Link.Sent);
        Assert.Equal(_fixture.AgentId, agentId);
        var sent = Assert.IsType<RunConfirmedPrinterActionRequest>(request);
        Assert.Equal(run.ConfirmedRevision, sent.Run.ConfirmedRevision);
        Assert.Equal(expected, sent.MaxDanger);
        Assert.Equal("light", sent.Run.ActionId);
        Assert.True(sent.Run.On);
    }

    [Theory]
    [InlineData(Role.Operator)]
    [InlineData(Role.Owner)]
    public async Task An_action_run_reads_the_printer_the_role_and_the_user_name_once(Role role)
    {
        var printer = await _fixture.CreatePrinter();
        var userId = _fixture.AddMember(role);
        var run = new PrinterActionRun("light", new Dictionary<string, string>(), On: true) { ConfirmedRevision = "v1:" + new string('A', 64) };
        var queries = new QueryCounter();

        await using var context = _fixture.NewContext(interceptor: queries);
        await NewService(context).RunAction(userId, printer.Id, run, CancellationToken.None);

        Assert.Equal(3, queries.Count);
    }

    [Fact]
    public async Task An_action_run_with_too_many_values_never_reaches_the_agent()
    {
        var printer = await _fixture.CreatePrinter();
        var values = Enumerable.Range(0, 33).ToDictionary(i => $"p{i}", _ => "1");

        await using var context = _fixture.NewContext();
        await Assert.ThrowsAsync<ValidationException>(
            () => NewService(context).RunAction(_fixture.UserId, printer.Id, new PrinterActionRun("macro", values), CancellationToken.None));
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task The_users_start_choices_go_with_the_start()
    {
        var printer = await _fixture.CreatePrinter();
        var choices = new PrintStartChoices(2, new Dictionary<string, string> { ["timelapse"] = "true" });

        await using var context = _fixture.NewContext();
        await NewService(context).StartPrint(_fixture.UserId, printer.Id, "benchy.gcode.3mf", choices, CancellationToken.None);

        var start = Assert.IsType<StartPrintRequest>(Assert.Single(_fixture.Link.Sent).Request);
        Assert.Equal(choices.Plate, start.Choices?.Plate);
        Assert.Equal(choices.Options, start.Choices?.Options);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 33)]
    public async Task Start_choices_out_of_bounds_are_refused(int plate, int optionCount)
    {
        var printer = await _fixture.CreatePrinter();
        var options = Enumerable.Range(0, optionCount).ToDictionary(i => $"option{i}", _ => "true");

        await using var context = _fixture.NewContext();
        await Assert.ThrowsAsync<ValidationException>(() => NewService(context)
            .StartPrint(_fixture.UserId, printer.Id, "benchy.gcode.3mf", new PrintStartChoices(plate, options), CancellationToken.None));
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task Too_many_shown_filaments_are_refused()
    {
        var printer = await _fixture.CreatePrinter();
        var choices = new PrintStartChoices(1) { ShownFilaments = [.. Enumerable.Repeat(new PlateFilament("PLA"), 257)] };

        await using var context = _fixture.NewContext();
        await Assert.ThrowsAsync<ValidationException>(() => NewService(context)
            .StartPrint(_fixture.UserId, printer.Id, "benchy.gcode.3mf", choices, CancellationToken.None));
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task The_start_plan_is_asked_of_the_printers_agent()
    {
        var printer = await _fixture.CreatePrinter();

        await using var context = _fixture.NewContext();
        await NewService(context).GetPrintStartPlan(_fixture.UserId, printer.Id, "benchy.gcode.3mf", CancellationToken.None);

        var (agentId, request) = Assert.Single(_fixture.Link.Sent);
        Assert.Equal(_fixture.AgentId, agentId);
        Assert.Equal(new GetPrintStartPlanRequest(printer.Id, "benchy.gcode.3mf"), request);
    }

    [Fact]
    public async Task A_downloaded_file_is_read_from_the_printers_agent_piece_by_piece()
    {
        var printer = await _fixture.CreatePrinter();
        var content = Enumerable.Range(0, 10).Select(i => (byte)i).ToArray();
        _fixture.Link.Downloadable["benchy.gcode"] = content;

        await using var context = _fixture.NewContext();
        await using var stream = await NewService(context).OpenFile(_fixture.UserId, printer.Id, "benchy.gcode", CancellationToken.None);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, CancellationToken.None);

        Assert.Equal(content, copy.ToArray());
        Assert.All(_fixture.Link.Sent, sent => Assert.Equal(_fixture.AgentId, sent.AgentId));
        Assert.Equal(new DownloadPrinterFileRequest(printer.Id, "benchy.gcode"), _fixture.Link.Sent[0].Request);
        // Three pieces of the file and the empty one that ends it; nothing to abort.
        Assert.Equal(4, _fixture.Link.Sent.Count(s => s.Request is DownloadChunkRequest));
        Assert.DoesNotContain(_fixture.Link.Sent, s => s.Request is AbortDownloadRequest);
    }

    [Fact]
    public async Task A_download_closed_before_its_end_is_discarded_on_the_agent()
    {
        var printer = await _fixture.CreatePrinter();
        _fixture.Link.Downloadable["benchy.gcode"] = new byte[10];

        await using var context = _fixture.NewContext();
        var stream = await NewService(context).OpenFile(_fixture.UserId, printer.Id, "benchy.gcode", CancellationToken.None);
        await stream.ReadExactlyAsync(new byte[2], CancellationToken.None);
        await stream.DisposeAsync();

        var started = Assert.IsType<DownloadPrinterFileRequest>(_fixture.Link.Sent[0].Request);
        var abort = Assert.IsType<AbortDownloadRequest>(_fixture.Link.Sent[^1].Request);
        Assert.Equal(Assert.IsType<DownloadChunkRequest>(_fixture.Link.Sent[1].Request).DownloadId, abort.DownloadId);
    }

    [Fact]
    public async Task A_file_the_printer_does_not_have_fails_before_anything_is_returned()
    {
        var printer = await _fixture.CreatePrinter();

        await using var context = _fixture.NewContext();
        await Assert.ThrowsAsync<NotFoundException>(() =>
            NewService(context).OpenFile(_fixture.UserId, printer.Id, "missing.gcode", CancellationToken.None));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task A_download_without_a_file_name_is_refused_before_it_reaches_the_agent(string fileName)
    {
        var printer = await _fixture.CreatePrinter();

        await using var context = _fixture.NewContext();
        await Assert.ThrowsAsync<ValidationException>(() =>
            NewService(context).OpenFile(_fixture.UserId, printer.Id, fileName, CancellationToken.None));
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task A_user_outside_the_workspace_cannot_command_a_printer()
    {
        var printer = await _fixture.CreatePrinter();

        await using var context = _fixture.NewContext();
        var service = NewService(context);
        var stranger = Guid.NewGuid();

        await Assert.ThrowsAsync<AuthenticationException>(() => service.StopPrint(stranger, printer.Id, CancellationToken.None));
        await Assert.ThrowsAsync<AuthenticationException>(() => service.SendConsoleCommand(stranger, printer.Id, "M112", CancellationToken.None));
        await Assert.ThrowsAsync<AuthenticationException>(() => service.GetFiles(stranger, printer.Id, CancellationToken.None));
        await Assert.ThrowsAsync<AuthenticationException>(
            () => service.UploadFile(stranger, printer.Id, new MemoryStream([1, 2, 3]), "a.gcode", overwrite: true, CancellationToken.None));
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task File_details_are_asked_of_the_printers_agent_for_the_named_files()
    {
        var printer = await _fixture.CreatePrinter();

        await using var context = _fixture.NewContext();
        await NewService(context).GetFileDetails(_fixture.UserId, printer.Id, ["a.gcode.3mf", "b.gcode.3mf"], CancellationToken.None);

        var (agentId, request) = Assert.Single(_fixture.Link.Sent);
        Assert.Equal(_fixture.AgentId, agentId);
        var details = Assert.IsType<GetPrinterFileDetailsRequest>(request);
        Assert.Equal(["a.gcode.3mf", "b.gcode.3mf"], details.FileNames);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public async Task File_details_are_asked_for_at_least_one_and_at_most_fifty_files(int count)
    {
        var printer = await _fixture.CreatePrinter();
        var names = Enumerable.Range(0, count).Select(i => $"{i}.gcode.3mf").ToList();

        await using var context = _fixture.NewContext();
        await Assert.ThrowsAsync<ValidationException>(
            () => NewService(context).GetFileDetails(_fixture.UserId, printer.Id, names, CancellationToken.None));
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task A_move_out_of_bounds_is_never_sent_to_the_agent()
    {
        var printer = await _fixture.CreatePrinter();

        await using var context = _fixture.NewContext();
        await Assert.ThrowsAsync<ValidationException>(
            () => NewService(context).MovePrinter(_fixture.UserId, printer.Id, MotionAxis.Z, 50, CancellationToken.None));
        Assert.Empty(_fixture.Link.Sent);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(500, true)]
    [InlineData(-1, false)]
    [InlineData(501, false)]
    public async Task A_temperature_is_sent_to_the_agent_only_within_bounds(int celsius, bool sent)
    {
        var printer = await _fixture.CreatePrinter();

        await using var context = _fixture.NewContext();
        var error = await Record.ExceptionAsync(
            () => NewService(context).SetTemperature(_fixture.UserId, printer.Id, "bed", celsius, CancellationToken.None));

        if (sent)
        {
            Assert.Null(error);
            Assert.Equal(new SetTemperatureRequest(printer.Id, "bed", celsius), Assert.Single(_fixture.Link.Sent).Request);
        }
        else
        {
            Assert.IsType<ValidationException>(error);
            Assert.Empty(_fixture.Link.Sent);
        }
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(-10, true)]
    [InlineData(0, false)]
    [InlineData(9, false)]
    [InlineData(100, false)]
    [InlineData(int.MinValue, false)]
    public async Task Only_an_allowed_length_of_filament_reaches_the_agent(int distanceMm, bool sent)
    {
        var printer = await _fixture.CreatePrinter();

        await using var context = _fixture.NewContext();
        var error = await Record.ExceptionAsync(
            () => NewService(context).ExtrudeFilament(_fixture.UserId, printer.Id, "nozzle", distanceMm, CancellationToken.None));

        if (sent)
        {
            Assert.Null(error);
            Assert.Equal(new ExtrudeFilamentRequest(printer.Id, "nozzle", distanceMm), Assert.Single(_fixture.Link.Sent).Request);
        }
        else
        {
            Assert.IsType<ValidationException>(error);
            Assert.Empty(_fixture.Link.Sent);
        }
    }

    [Theory]
    [InlineData("F72323", true)]
    [InlineData("f72323", true)]
    [InlineData("", false)]
    [InlineData("#F7232", false)]
    [InlineData("F72323FF", false)]
    [InlineData("red", false)]
    public async Task Only_a_colour_of_six_hex_digits_reaches_the_agent(string color, bool sent)
    {
        var printer = await _fixture.CreatePrinter();
        var edit = new FilamentEdit("ams:2", null, color, "PLA", "161616");

        await using var context = _fixture.NewContext();
        var error = await Record.ExceptionAsync(
            () => NewService(context).EditFilament(_fixture.UserId, printer.Id, edit, CancellationToken.None));

        if (sent)
        {
            Assert.Null(error);
            Assert.Equal(new EditFilamentRequest(printer.Id, edit), Assert.Single(_fixture.Link.Sent).Request);
        }
        else
        {
            Assert.IsType<ValidationException>(error);
            Assert.Empty(_fixture.Link.Sent);
        }
    }

    [Fact]
    public async Task A_printer_without_an_agent_cannot_be_commanded()
    {
        var printer = await _fixture.CreatePrinter();
        _fixture.UnassignPrinter(printer.Id);

        await using var context = _fixture.NewContext();
        await Assert.ThrowsAsync<ValidationException>(
            () => NewService(context).PausePrint(_fixture.UserId, printer.Id, CancellationToken.None));
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task An_uploaded_file_is_sent_in_pieces_and_then_stored_on_the_printer()
    {
        var printer = await _fixture.CreatePrinter();

        await using var context = _fixture.NewContext();
        await NewService(context).UploadFile(
            _fixture.UserId, printer.Id, new MemoryStream([1, 2, 3, 4, 5, 6]), "a.gcode", overwrite: true, CancellationToken.None);

        Assert.All(_fixture.Link.Sent, sent => Assert.Equal(_fixture.AgentId, sent.AgentId));
        var requests = _fixture.Link.Sent.Select(s => s.Request).ToList();
        Assert.IsType<BeginUploadRequest>(requests[0]);
        var chunks = requests.OfType<UploadChunkRequest>().ToList();
        Assert.Equal([1, 2, 3, 4, 5, 6], chunks.SelectMany(c => c.Data));
        Assert.Equal(new StorePrinterFileRequest(printer.Id, _fixture.Link.UploadId, "a.gcode") { Overwrite = true }, requests[^1]);
    }

    [Fact]
    public async Task An_upload_the_user_did_not_let_overwrite_is_sent_only_when_the_printer_lacks_the_file()
    {
        var printer = await _fixture.CreatePrinter();
        _fixture.Link.Files.Add(new PrintMetadata("a.gcode", 10, null, null, null));
        await using var context = _fixture.NewContext();
        var service = NewService(context);

        await Assert.ThrowsAsync<FileExistsException>(() => service.UploadFile(
            _fixture.UserId, printer.Id, new MemoryStream([1]), "a.gcode", overwrite: false, CancellationToken.None));
        Assert.DoesNotContain(_fixture.Link.Sent, s => s.Request is BeginUploadRequest);

        await service.UploadFile(_fixture.UserId, printer.Id, new MemoryStream([1]), "b.gcode", overwrite: false, CancellationToken.None);
        Assert.Equal(new StorePrinterFileRequest(printer.Id, _fixture.Link.UploadId, "b.gcode"), _fixture.Link.Sent[^1].Request);
    }

    [Fact]
    public async Task An_upload_is_not_sent_when_the_printer_cannot_be_checked()
    {
        var printer = await _fixture.CreatePrinter();
        _fixture.Link.TimedOut = typeof(FindPrinterFileRequest);
        await using var context = _fixture.NewContext();

        await Assert.ThrowsAsync<AgentTimeoutException>(() => NewService(context).UploadFile(
            _fixture.UserId, printer.Id, new MemoryStream([1]), "a.gcode", overwrite: false, CancellationToken.None));

        Assert.DoesNotContain(_fixture.Link.Sent, s => s.Request is BeginUploadRequest or StorePrinterFileRequest);
    }

    [Fact]
    public async Task An_upload_cut_off_halfway_is_discarded_on_the_agent_and_not_stored()
    {
        var printer = await _fixture.CreatePrinter();

        await using var context = _fixture.NewContext();
        await Assert.ThrowsAsync<IOException>(() => NewService(context).UploadFile(
            _fixture.UserId, printer.Id, new BrokenStream(readsBeforeFailing: 1), "a.gcode", overwrite: true, CancellationToken.None));

        var requests = _fixture.Link.Sent.Select(s => s.Request).ToList();
        Assert.Equal(new AbortUploadRequest(_fixture.Link.UploadId), requests[^1]);
        Assert.DoesNotContain(requests, r => r is StorePrinterFileRequest);
    }

    [Fact]
    public async Task An_upload_the_agent_did_not_confirm_in_time_is_not_left_behind_on_it()
    {
        var printer = await _fixture.CreatePrinter();
        _fixture.Link.TimedOut = typeof(StorePrinterFileRequest);

        await using var context = _fixture.NewContext();
        await Assert.ThrowsAsync<AgentTimeoutException>(() => NewService(context).UploadFile(
            _fixture.UserId, printer.Id, new MemoryStream([1, 2, 3]), "a.gcode", overwrite: true, CancellationToken.None));

        Assert.Equal(new AbortUploadRequest(_fixture.Link.UploadId), _fixture.Link.Sent[^1].Request);
    }

    [Fact]
    public async Task A_saved_printer_is_tested_by_its_own_agent_with_its_saved_secrets()
    {
        var printer = await _fixture.CreatePrinter();
        var foreignAgent = _fixture.AddForeignAgent();

        await using var context = _fixture.NewContext();
        var result = await NewService(context).TestConnection(
            _fixture.UserId,
            _fixture.WorkspaceId,
            "octagrid.bambu-mqtt",
            new Dictionary<string, string> { ["url"] = "192.168.1.9" },
            printer.Id,
            foreignAgent,
            CancellationToken.None);

        Assert.True(result.Success);
        var (agentId, request) = Assert.Single(_fixture.Link.Sent);
        Assert.Equal(_fixture.AgentId, agentId);
        var test = Assert.IsType<TestConnectionRequest>(request);
        Assert.Equal("192.168.1.9", test.Settings["url"]);
        Assert.Equal("123456", test.Settings["apiKey"]);
        Assert.Equal(printer.Id, test.PrinterId);
    }

    [Theory]
    [InlineData("octagrid.moonraker")]
    [InlineData("acme.other")]
    public async Task The_saved_secrets_of_a_printer_are_not_sent_to_another_connector(string otherConnector)
    {
        var printer = await _fixture.CreatePrinter();

        await using var context = _fixture.NewContext();
        await Assert.ThrowsAsync<ValidationException>(() => NewService(context).TestConnection(
            _fixture.UserId,
            _fixture.WorkspaceId,
            otherConnector,
            new Dictionary<string, string> { ["url"] = "192.168.1.9" },
            printer.Id,
            agentId: null,
            CancellationToken.None));

        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task A_saved_printer_cannot_be_tested_by_a_user_outside_its_workspace()
    {
        var printer = await _fixture.CreatePrinter();

        await using var context = _fixture.NewContext();
        await Assert.ThrowsAsync<AuthenticationException>(() => NewService(context).TestConnection(
            Guid.NewGuid(),
            _fixture.WorkspaceId,
            "octagrid.bambu-mqtt",
            new Dictionary<string, string>(),
            printer.Id,
            agentId: null,
            CancellationToken.None));

        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task A_new_printer_is_tested_by_the_agent_that_is_named()
    {
        var second = _fixture.AddAgent();

        await using var context = _fixture.NewContext();
        await NewService(context).TestConnection(
            _fixture.UserId,
            _fixture.WorkspaceId,
            "octagrid.bambu-mqtt",
            new Dictionary<string, string> { ["url"] = "192.168.1.9" },
            printerId: null,
            second,
            CancellationToken.None);

        var (agentId, request) = Assert.Single(_fixture.Link.Sent);
        Assert.Equal(second, agentId);
        Assert.Null(Assert.IsType<TestConnectionRequest>(request).PrinterId);
    }

    [Fact]
    public async Task A_new_printer_without_a_named_agent_is_tested_by_the_only_agent_of_its_workspace()
    {
        await using var context = _fixture.NewContext();
        await NewService(context).TestConnection(
            _fixture.UserId,
            _fixture.WorkspaceId,
            "octagrid.bambu-mqtt",
            new Dictionary<string, string> { ["url"] = "192.168.1.9" },
            printerId: null,
            agentId: null,
            CancellationToken.None);

        Assert.Equal(_fixture.AgentId, Assert.Single(_fixture.Link.Sent).AgentId);
    }

    [Fact]
    public async Task A_new_printer_cannot_be_tested_without_an_agent_or_on_an_agent_the_user_cannot_use()
    {
        _fixture.AddAgent();
        var foreignAgent = _fixture.AddForeignAgent();
        var settings = new Dictionary<string, string> { ["url"] = "192.168.1.9" };
        var workspaceId = _fixture.WorkspaceId;

        await using var context = _fixture.NewContext();
        var service = NewService(context);

        await Assert.ThrowsAsync<ValidationException>(
            () => service.TestConnection(_fixture.UserId, workspaceId, "octagrid.bambu-mqtt", settings, null, null, CancellationToken.None));
        await Assert.ThrowsAsync<AuthenticationException>(
            () => service.TestConnection(_fixture.UserId, workspaceId, "octagrid.bambu-mqtt", settings, null, foreignAgent, CancellationToken.None));
        await Assert.ThrowsAsync<NotFoundException>(
            () => service.TestConnection(_fixture.UserId, workspaceId, "octagrid.bambu-mqtt", settings, null, Guid.NewGuid(), CancellationToken.None));
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task A_new_printer_cannot_be_tested_in_a_workspace_the_user_is_not_a_member_of()
    {
        var foreignAgent = _fixture.AddForeignAgent();
        await using var context = _fixture.NewContext();
        var foreignWorkspace = context.Agents.Single(a => a.Id == foreignAgent).WorkspaceId;

        await Assert.ThrowsAsync<AuthenticationException>(() => NewService(context).TestConnection(
            _fixture.UserId,
            foreignWorkspace,
            "octagrid.bambu-mqtt",
            new Dictionary<string, string> { ["url"] = "192.168.1.9" },
            printerId: null,
            agentId: null,
            CancellationToken.None));
        Assert.Empty(_fixture.Link.Sent);
    }

    /// <summary>Content that breaks off after a few reads, as a file on a disconnected drive.</summary>
    private sealed class BrokenStream : MemoryStream
    {
        private int _readsLeft;

        public BrokenStream(int readsBeforeFailing) : base([1, 2, 3, 4, 5, 6, 7, 8])
        {
            _readsLeft = readsBeforeFailing;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _readsLeft-- > 0 ? base.ReadAsync(buffer, cancellationToken) : throw new IOException("The drive was disconnected.");
    }
}
