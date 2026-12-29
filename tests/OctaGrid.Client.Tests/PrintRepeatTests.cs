using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Library;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Client.Tests;

/// <summary>
/// Repeating a print: the library file is sent only once the user agrees, the start dialog opens with the print's
/// plate and options, and nothing starts until the user confirms there.
/// </summary>
public class PrintRepeatTests
{
    private static readonly Guid PrinterId = Guid.NewGuid();
    private static readonly Guid LibraryFileId = Guid.NewGuid();
    private static readonly PrintStartChoices Previous = new(2, new Dictionary<string, string> { ["timelapse"] = "true" });

    private readonly PrintHistoryViewModelTests.FakeHistory _history = new();
    private readonly PrinterPageTabsTests.FakeCommands _commands = new();
    private readonly SentFiles _library = new();
    private readonly PrinterPageTabsTests.RecordingNotifications _notifications = new();
    private readonly List<string> _steps = [];
    private PrintStartViewModel? _dialog;
    private (string Message, string Confirm)? _question;

    private PrintHistoryViewModel Page(PrintStartChoices? answer, bool sendFromLibrary = true) =>
        new(_history, new ApplicationState(new InMemorySettingsStore(new ClientSettings())), new ByteArrayImageCache(), repeat: new PrintRepeatServices(_commands, _library, _notifications))
        {
            AskToStart = async start =>
            {
                _dialog = start;
                _steps.Add("start dialog");
                return answer is not null && await start.SubmitAsync(answer) ? answer : null;
            },
            AskToConfirm = (_, message, confirm, _) =>
            {
                _question = (message, confirm);
                _steps.Add("send question");
                return Task.FromResult(sendFromLibrary);
            },
        };

    private static PrintJobRowViewModel Row() =>
        new(new PrintJobResponse(Guid.NewGuid(), PrinterId, "Voron", "part.gcode", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, PrintOutcome.Completed));

    private void Plan(
        PrintRepeatSource source, string? fileName = "part.gcode", Guid? libraryFileId = null, PrintRepeatUnavailable? unavailable = null, bool replaces = false) =>
        _history.RepeatPlan = new PrintRepeatPlan(Guid.Empty, PrinterId, source)
        {
            FileName = fileName,
            LibraryFileId = libraryFileId,
            ReplacesPrinterFile = replaces,
            Choices = Previous,
            Unavailable = unavailable,
        };

    [Fact]
    public async Task A_file_still_on_the_printer_opens_the_start_dialog_with_the_prints_choices_and_starts_what_the_user_chose()
    {
        Plan(PrintRepeatSource.Printer);
        var chosen = new PrintStartChoices(1);

        await Page(chosen).RepeatCommand.ExecuteAsync(Row());

        Assert.Equal(["start dialog"], _steps);
        Assert.Equal("part.gcode", _dialog?.FileName);
        Assert.False(_dialog?.HasWarning);
        Assert.Equal(["part.gcode"], _commands.Started);
        Assert.Same(chosen, _commands.StartChoices.Single());
        Assert.Empty(_library.Sent);
    }

    [Fact]
    public async Task A_library_file_is_sent_once_the_user_agrees_and_before_the_start_dialog()
    {
        Plan(PrintRepeatSource.LibraryFile, libraryFileId: LibraryFileId);
        _library.OnSend = () => _steps.Add("sent");

        await Page(new PrintStartChoices()).RepeatCommand.ExecuteAsync(Row());

        Assert.Equal(["send question", "sent", "start dialog"], _steps);
        Assert.Equal([(LibraryFileId, PrinterId)], _library.Sent);
        Assert.Equal(["part.gcode"], _commands.Started);
        Assert.Equal(["part.gcode"], _notifications.Progress);
        Assert.Equal(("Voron no longer has the file. Send \"part.gcode\" from the library to Voron?", "Send"), _question);
    }

    [Fact]
    public async Task A_library_file_that_replaces_a_file_on_the_printer_says_so_before_sending()
    {
        Plan(PrintRepeatSource.LibraryFile, libraryFileId: LibraryFileId, replaces: true);

        await Page(answer: null).RepeatCommand.ExecuteAsync(Row());

        Assert.Equal(
            ("Voron has a file named \"part.gcode\" that may not be the one printed. Replace it with the library's \"part.gcode\"?", "Replace"),
            _question);
    }

    [Fact]
    public async Task A_replacement_the_user_agreed_to_is_not_asked_about_again()
    {
        _library.HasFile = true;
        Plan(PrintRepeatSource.LibraryFile, libraryFileId: LibraryFileId, replaces: true);

        await Page(answer: null).RepeatCommand.ExecuteAsync(Row());

        Assert.Equal(["send question", "start dialog"], _steps);
        Assert.Single(_library.Sent);
    }

    [Fact]
    public async Task A_file_that_appeared_on_the_printer_meanwhile_is_replaced_only_after_another_question()
    {
        _library.HasFile = true;
        Plan(PrintRepeatSource.LibraryFile, libraryFileId: LibraryFileId);

        await Page(answer: null).RepeatCommand.ExecuteAsync(Row());

        Assert.Equal(["send question", "send question", "start dialog"], _steps);
        Assert.Equal(
            ("The printer already has a file named \"part.gcode\". Replace it with the library's \"part.gcode\"?", "Replace"),
            _question);
        Assert.Single(_library.Sent);
    }

    [Fact]
    public void The_printer_page_history_asks_through_its_own_view()
    {
        var history = Page(new PrintStartChoices());

        var printer = history.ForPrinter(PrinterId, "Voron");

        Assert.Same(printer, printer.AskToStart.Target);
        Assert.Same(printer, printer.AskToConfirm.Target);
    }

    [Fact]
    public async Task Declining_to_send_the_library_file_sends_and_starts_nothing()
    {
        Plan(PrintRepeatSource.SameNameInLibrary, libraryFileId: LibraryFileId);

        await Page(new PrintStartChoices(), sendFromLibrary: false).RepeatCommand.ExecuteAsync(Row());

        Assert.Equal(["send question"], _steps);
        Assert.Empty(_library.Sent);
        Assert.Empty(_commands.Started);
    }

    [Fact]
    public async Task Cancelling_the_start_dialog_starts_nothing()
    {
        Plan(PrintRepeatSource.Printer);

        await Page(answer: null).RepeatCommand.ExecuteAsync(Row());

        Assert.Equal(["start dialog"], _steps);
        Assert.Empty(_commands.Started);
        Assert.Empty(_notifications.Successes);
    }

    [Fact]
    public async Task A_changed_file_on_the_printer_is_started_only_after_a_warning_in_the_start_dialog()
    {
        Plan(PrintRepeatSource.ChangedOnPrinter);

        await Page(answer: null).RepeatCommand.ExecuteAsync(Row());

        Assert.True(_dialog?.HasWarning);
    }

    [Fact]
    public async Task A_print_that_cannot_be_repeated_says_why_and_opens_nothing()
    {
        Plan(PrintRepeatSource.None, fileName: null, unavailable: PrintRepeatUnavailable.PrinterBusy);

        await Page(new PrintStartChoices()).RepeatCommand.ExecuteAsync(Row());

        Assert.Empty(_steps);
        Assert.Empty(_commands.Started);
        Assert.Equal(("Cannot repeat this print", "Voron is busy. Repeat the print once it is free."), _notifications.Infos.Single());
    }

    [Fact]
    public async Task A_failed_send_is_shown_and_starts_nothing()
    {
        Plan(PrintRepeatSource.LibraryFile, libraryFileId: LibraryFileId);
        _library.SendFailure = new OctaGrid.Extensions.Models.Exceptions.ValidationException("printerId", "This printer cannot receive part.gcode.");

        await Page(new PrintStartChoices()).RepeatCommand.ExecuteAsync(Row());

        Assert.Equal(("Print not repeated", "This printer cannot receive part.gcode."), _notifications.Errors.Single());
        Assert.DoesNotContain("start dialog", _steps);
        Assert.Empty(_commands.Started);
    }

    [Theory]
    [InlineData(PrintOutcome.Completed, true, true)]
    [InlineData(null, true, false)]
    [InlineData(PrintOutcome.Failed, false, false)]
    public void Only_an_ended_print_on_a_printer_that_still_exists_offers_repeat(PrintOutcome? outcome, bool printerExists, bool offered)
    {
        var row = new PrintJobRowViewModel(new PrintJobResponse(
            Guid.NewGuid(), printerExists ? PrinterId : null, "Voron", "part.gcode", DateTimeOffset.UnixEpoch, null, outcome));

        Assert.Equal(offered, row.CanRepeat);
    }

    [Fact]
    public async Task The_start_dialog_chooses_the_previous_plate_and_options_again()
    {
        var plan = DesignTime.DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf") with
        {
            Plates = [new PrintPlate(1), new PrintPlate(2, Problem: "No loaded spool matches."), new PrintPlate(3)],
        };
        var commands = new PrinterPageTabsTests.FakeCommands { Plan = plan };
        var start = new PrintStartViewModel(PrinterId, "X1C", "benchy.gcode.3mf", commands, previous: new PrintStartChoices(3, new Dictionary<string, string> { ["timelapse"] = "true" }));
        var unstartable = new PrintStartViewModel(PrinterId, "X1C", "benchy.gcode.3mf", commands, previous: new PrintStartChoices(2));

        await start.LoadCommand.ExecuteAsync(null);
        await unstartable.LoadCommand.ExecuteAsync(null);

        Assert.Equal(3, start.SelectedPlate?.Number);
        Assert.Equal(1, unstartable.SelectedPlate?.Number);
        Assert.Equal("true", start.Choices().Options?["timelapse"]);
    }

    private sealed class SentFiles : ILibraryClient
    {
        public List<(Guid FileId, Guid PrinterId)> Sent { get; } = [];

        public Exception? SendFailure { get; set; }

        /// <summary>Refuses a send that may not overwrite.</summary>
        public bool HasFile { get; set; }

        public Action? OnSend { get; set; }

        public Task SendToPrinterAsync(Guid fileId, Guid printerId, bool overwrite, CancellationToken cancellationToken)
        {
            if (SendFailure is not null)
            {
                return Task.FromException(SendFailure);
            }

            if (HasFile && !overwrite)
            {
                return Task.FromException(FileExistsException.Named("part.gcode"));
            }

            Sent.Add((fileId, printerId));
            OnSend?.Invoke();
            return Task.CompletedTask;
        }

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<LibraryResponse> GetLibraryAsync(Guid workspaceId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<LibraryFileResponse> AddFileAsync(Guid folderId, Stream content, string fileName, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<LibraryFileResponse> RenameFileAsync(Guid fileId, string name, long version, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<LibraryFileResponse> MoveFileAsync(Guid fileId, Guid folderId, long version, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeleteFileAsync(Guid fileId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Stream> OpenFileAsync(Guid fileId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrintThumbnail?> GetThumbnailAsync(Guid fileId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<LibraryFolderResponse> CreateFolderAsync(Guid parentFolderId, string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RenameFolderAsync(Guid folderId, string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task MoveFolderAsync(Guid folderId, Guid parentFolderId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeleteFolderAsync(Guid folderId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
