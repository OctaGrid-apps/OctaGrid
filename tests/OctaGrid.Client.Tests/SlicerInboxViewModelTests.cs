using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Library;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>
/// What the user does with files slicers uploaded: a file leaves the inbox only once it is where the user wanted it, a
/// second try adds no second copy, and "upload and print" starts nothing without a confirmation.
/// </summary>
public class SlicerInboxViewModelTests
{
    private readonly PrinterPageTabsTests.FakeCommands _commands = new();
    private readonly FakeInbox _inbox = new();
    private readonly LibraryViewModelTests.FakeLibrary _library = new();
    private readonly PrinterPageTabsTests.RecordingNotifications _notifications = new();
    private readonly DashboardFilterTests.FakePrintersClient _printers = new();
    private readonly List<string> _questions = [];
    private readonly List<string> _startDialogs = [];
    private readonly ApplicationState _state = new(new InMemorySettingsStore(new ClientSettings())) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab" } };
    private IReadOnlyList<LibraryPrinterChoice> _offered = [];
    private bool _agree = true;
    private PrintStartChoices? _startAnswer;

    public SlicerInboxViewModelTests()
    {
        _commands.ConnectorList.Clear();
        _commands.ConnectorList.Add(Connector("gcode", ".gcode"));
        _commands.ConnectorList.Add(Connector("threemf", ".3mf"));
        AddPrinter("Voron", "gcode");
        AddPrinter("X1C", "threemf");
    }

    private static ConnectorDescriptor Connector(string id, string extension) =>
        new(id, id, "1.0.0", "Acme", ConnectorCapabilities.Files, []) { UploadExtensions = [extension] };

    private void AddPrinter(string name, string connector, UniversalPrinterState state = UniversalPrinterState.Idle) =>
        _printers.Printers.Add(new PrinterResponse(Guid.NewGuid(), name, connector, new Dictionary<string, string>(), [], true, 1, _commands.AgentId, state));

    private SlicerInboxViewModel Page() =>
        new(
            new PrintRepeatServices(_commands, _library, _notifications),
            _printers,
            _commands.Catalog(),
            _state,
            new WorkspacePermissions(_state),
            inbox: _inbox)
        {
            ChoosePrinter = (_, printers) =>
            {
                _offered = printers;
                return Task.FromResult(printers.FirstOrDefault());
            },
            AskToConfirm = (title, _, _, _) =>
            {
                _questions.Add(title);
                return Task.FromResult(_agree);
            },
            AskToStart = async start =>
            {
                _startDialogs.Add(start.PrinterName);
                return _startAnswer is { } answer && await start.SubmitAsync(answer) ? answer : null;
            },
        };

    [Fact]
    public async Task Adding_to_the_library_moves_the_file_there()
    {
        _inbox.Add("part.gcode");
        var page = Page();

        await page.AddToLibraryCommand.ExecuteAsync(page.Files.Single());

        Assert.Equal("part.gcode", _library.Files.Single().Name);
        Assert.Empty(_inbox.Files);
    }

    [Fact]
    public async Task A_file_the_library_refuses_stays_in_the_inbox_and_the_user_is_told_why()
    {
        _inbox.Add("part.gcode");
        _library.Refused["part.gcode"] = new ValidationException("file", "The library is full.");
        var page = Page();

        await page.AddToLibraryCommand.ExecuteAsync(page.Files.Single());

        Assert.Single(_inbox.Files);
        Assert.Equal(("File not added", "The library is full."), _notifications.Errors.Single());
        Assert.False(page.IsBusy);
    }

    [Fact]
    public async Task Sending_offers_only_printers_that_take_the_file_and_then_removes_it()
    {
        _inbox.Add("part.gcode");
        var page = Page();

        await page.SendToPrinterCommand.ExecuteAsync(page.Files.Single());

        Assert.Equal(["Voron"], _offered.Select(p => p.Name));
        Assert.Equal((_library.Files.Single().Id, _printers.Printers[0].Id, false), _library.Sent.Single());
        Assert.Empty(_inbox.Files);
        Assert.Empty(_startDialogs);
    }

    [Fact]
    public async Task Sending_again_after_a_failure_uses_the_library_file_of_the_first_try()
    {
        _inbox.Add("part.gcode");
        _library.SendFailure = new ValidationException("printer", "The printer is offline.");
        var page = Page();

        await page.SendToPrinterCommand.ExecuteAsync(page.Files.Single());
        Assert.Single(_inbox.Files);
        Assert.Equal(("File not sent", "The printer is offline."), _notifications.Errors.Single());

        _library.SendFailure = null;
        await page.SendToPrinterCommand.ExecuteAsync(page.Files.Single());

        Assert.Equal(_library.Files.Single().Id, _library.Sent.Single().FileId);
        Assert.Empty(_inbox.Files);
    }

    [Fact]
    public async Task A_library_file_deleted_since_the_first_try_is_added_again()
    {
        _inbox.Add("part.gcode", f => f with { LibraryFileId = Guid.NewGuid() });
        var page = Page();

        await page.SendToPrinterCommand.ExecuteAsync(page.Files.Single());

        Assert.Equal(_library.Files.Single().Id, _library.Sent.Single().FileId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_on_the_printer_is_overwritten_only_when_the_user_agrees(bool agree)
    {
        _agree = agree;
        _library.PrinterHasFile = true;
        _inbox.Add("part.gcode", f => f with { PrintRequested = true });
        var page = Page();

        await page.SendToPrinterCommand.ExecuteAsync(page.Files.Single());

        Assert.Equal(["Overwrite file"], _questions);
        Assert.Equal(agree ? 1 : 0, _library.Sent.Count);
        Assert.Equal(agree ? 0 : 1, _inbox.Files.Count);
        Assert.Equal(agree ? 1 : 0, _startDialogs.Count);
    }

    [Fact]
    public async Task A_project_that_is_not_sliced_is_not_offered_to_a_printer()
    {
        _inbox.Add("project.3mf", f => f with { Format = LibraryFileFormat.ProjectThreeMf });
        var page = Page();
        var row = page.Files.Single();

        await page.SendToPrinterCommand.ExecuteAsync(row);

        Assert.False(row.CanPrint);
        Assert.Contains("slice it first", row.DetailsText);
        Assert.Empty(_offered);
        Assert.Empty(_library.Sent);
        Assert.Single(_inbox.Files);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Upload_and_print_asks_before_it_starts(bool confirm)
    {
        _startAnswer = confirm ? new PrintStartChoices() : null;
        _inbox.Add("part.gcode", f => f with { PrintRequested = true });
        var page = Page();

        await page.SendToPrinterCommand.ExecuteAsync(page.Files.Single());

        Assert.Equal(["Voron"], _startDialogs);
        Assert.Equal(confirm ? ["part.gcode"] : [], _commands.Started);
    }

    [Fact]
    public async Task Another_workspace_selected_while_sending_does_not_change_where_the_print_is_offered()
    {
        var workspace = _state.SelectedWorkspace!.Id;
        _library.AfterSend = () => _state.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Other", Permissions = [] };
        _inbox.Add("part.gcode", f => f with { PrintRequested = true });
        var page = Page();

        await page.SendToPrinterCommand.ExecuteAsync(page.Files.Single());

        Assert.Equal(["Voron"], _startDialogs);
        Assert.Equal(workspace, _printers.LastReadWorkspace);
    }

    [Theory]
    [InlineData(UniversalPrinterState.Printing)]
    [InlineData(UniversalPrinterState.Offline)]
    public async Task Upload_and_print_to_a_printer_that_is_not_ready_only_sends(UniversalPrinterState state)
    {
        _printers.Printers[0] = _printers.Printers[0] with { State = state };
        _inbox.Add("part.gcode", f => f with { PrintRequested = true });
        var page = Page();

        await page.SendToPrinterCommand.ExecuteAsync(page.Files.Single());

        Assert.Single(_library.Sent);
        Assert.Empty(_startDialogs);
        Assert.Equal("Print not started", _notifications.Infos.Single().Title);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Discarding_asks_first(bool agree)
    {
        _agree = agree;
        _inbox.Add("part.gcode");
        var page = Page();

        await page.DiscardCommand.ExecuteAsync(page.Files.Single());

        Assert.Equal(["Discard file"], _questions);
        Assert.Equal(agree ? 0 : 1, _inbox.Files.Count);
        Assert.Empty(_library.Files);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_received_file_is_announced_where_the_user_sees_it(bool inBackground)
    {
        var system = new RecordingSystemNotifications();
        var state = new ApplicationState(new InMemorySettingsStore(new ClientSettings())) { IsInBackground = inBackground };

        new SlicerUploadAlerts(_notifications, state, system).Announce(_inbox.Add("part.gcode"));

        var expected = ("File received", "part.gcode is waiting in the Library.");
        Assert.Equal(inBackground ? [expected] : [], system.Shown);
        Assert.Equal(inBackground ? [] : [expected], _notifications.Infos);
    }

    private sealed class RecordingSystemNotifications : ISystemNotifications
    {
        public event EventHandler? Activated
        {
            add { }
            remove { }
        }

        public List<(string Title, string Message)> Shown { get; } = [];

        public void Show(string title, string message) => Shown.Add((title, message));
    }

    private sealed class FakeInbox : ISlicerInbox
    {
        private readonly List<SlicerFile> _files = [];

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public event EventHandler<SlicerFile>? Received
        {
            add { }
            remove { }
        }

        public IReadOnlyList<SlicerFile> Files => _files.ToList();

        public SlicerFile Add(string name, Func<SlicerFile, SlicerFile>? with = null)
        {
            var file = new SlicerFile(Guid.NewGuid(), name, 1, DateTimeOffset.UnixEpoch, LibraryFileFormat.Gcode);
            _files.Add(with?.Invoke(file) ?? file);
            return _files[^1];
        }

        public Stream OpenRead(Guid id) => new MemoryStream([1]);

        public Task SetLibraryFileAsync(Guid id, Guid libraryFileId, CancellationToken cancellationToken)
        {
            var index = _files.FindIndex(f => f.Id == id);
            _files[index] = _files[index] with { LibraryFileId = libraryFileId };
            return Task.CompletedTask;
        }

        public Task RemoveAsync(Guid id, CancellationToken cancellationToken)
        {
            _files.RemoveAll(f => f.Id == id);
            return Task.CompletedTask;
        }
    }
}
