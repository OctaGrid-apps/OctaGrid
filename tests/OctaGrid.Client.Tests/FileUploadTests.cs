using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.Tests;

/// <summary>Uploading a file to a printer from its file list: what the user sees while it runs, after and when it fails.</summary>
public class FileUploadTests
{
    private readonly PrinterPageTabsTests.FakeCommands _commands = new();
    private readonly PrinterPageTabsTests.RecordingNotifications _notifications = new();
    private readonly FilePickerViewModel _picker;

    public FileUploadTests()
    {
        _picker = new FilePickerViewModel(Guid.NewGuid(), _commands, new ByteArrayImageCache(), notifications: _notifications);
    }

    private static UploadFileRequest Request(string fileName = "part.gcode") => new(new MemoryStream([1, 2, 3]), fileName);

    [Fact]
    public async Task An_upload_shows_that_it_is_running_until_the_printer_has_the_file()
    {
        var printerHasIt = new TaskCompletionSource();
        _commands.Upload = (_, _) => printerHasIt.Task;

        var upload = _picker.UploadFileCommand.ExecuteAsync(Request("part.gcode"));

        Assert.True(_picker.IsUploading);
        Assert.Equal("part.gcode", _picker.UploadingFileName);
        Assert.False(_picker.UploadFileCommand.CanExecute(Request()));

        printerHasIt.SetResult();
        await upload;

        Assert.False(_picker.IsUploading);
        Assert.Null(_picker.UploadingFileName);
        Assert.True(_picker.UploadFileCommand.CanExecute(Request()));
    }

    [Fact]
    public async Task A_finished_upload_is_reported_and_the_list_shows_the_file_without_a_refresh()
    {
        _commands.Upload = (name, _) =>
        {
            _commands.Files.Add(new PrintMetadata(name, 3, null, null, null));
            return Task.CompletedTask;
        };

        await _picker.UploadFileCommand.ExecuteAsync(Request("part.gcode"));

        var (_, Message) = Assert.Single(_notifications.Successes);
        Assert.Contains("part.gcode", Message);
        Assert.Empty(_notifications.Errors);
        Assert.Equal("part.gcode", Assert.Single(_picker.Files).Metadata.FileName);
    }

    [Fact]
    public async Task A_new_name_is_uploaded_without_a_question()
    {
        _picker.AskToOverwrite = (_, _) => throw new InvalidOperationException("Nothing to ask.");

        await _picker.UploadFileCommand.ExecuteAsync(Request("part.gcode"));

        Assert.Single(_notifications.Successes);
        Assert.Empty(_notifications.Errors);
    }

    [Fact]
    public async Task Overwriting_a_file_on_the_printer_sends_all_of_the_new_one_once_the_user_agrees()
    {
        var asked = new List<string>();
        _commands.OnPrinter.Add("part.gcode");
        _picker.AskToOverwrite = (name, _) =>
        {
            asked.Add(name);
            return Task.FromResult(true);
        };

        await _picker.UploadFileCommand.ExecuteAsync(Request("part.gcode"));

        Assert.Equal(["The printer already has a file named \"part.gcode\"."], asked);
        Assert.Equal(new byte[] { 1, 2, 3 }, _commands.Uploaded);
        Assert.Single(_notifications.Successes);
        Assert.Empty(_notifications.Errors);
    }

    [Fact]
    public async Task Declining_to_overwrite_leaves_the_printers_file_and_reports_nothing()
    {
        _commands.OnPrinter.Add("part.gcode");
        _picker.AskToOverwrite = (_, _) => Task.FromResult(false);

        await _picker.UploadFileCommand.ExecuteAsync(Request("part.gcode"));

        Assert.Null(_commands.Uploaded);
        Assert.Empty(_notifications.Successes);
        Assert.Empty(_notifications.Errors);
        Assert.False(_picker.IsUploading);
    }

    [Fact]
    public async Task A_second_upload_cannot_start_while_one_is_running()
    {
        var printerHasIt = new TaskCompletionSource();
        _commands.Upload = (_, _) => printerHasIt.Task;
        var first = _picker.UploadFileCommand.ExecuteAsync(Request("part.gcode"));

        await _picker.UploadFileCommand.ExecuteAsync(Request("part.gcode"));
        printerHasIt.SetResult();
        await first;

        Assert.Equal(["part.gcode"], _commands.Uploads);
    }

    // An AppException's message is written for the user; any other exception's is not, so it gets a general one.
    [Theory]
    [InlineData(true, "The printer could not be reached.")]
    [InlineData(false, "\"part.gcode\" could not be uploaded. The details are in the log.")]
    public async Task A_failed_upload_is_reported_and_can_be_tried_again(bool forTheUser, string expected)
    {
        Exception failure = forTheUser
            ? new StorageUnavailableException("The printer could not be reached.")
            : new HttpRequestException("connection refused");
        _commands.Upload = (_, _) => Task.FromException(failure);

        await _picker.UploadFileCommand.ExecuteAsync(Request("part.gcode"));

        var (_, Message) = Assert.Single(_notifications.Errors);
        Assert.Equal(expected, Message);
        Assert.Empty(_notifications.Successes);
        Assert.False(_picker.IsUploading);
        Assert.True(_picker.UploadFileCommand.CanExecute(Request()));
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(System.Runtime.InteropServices.COMException))]
    public async Task A_file_that_cannot_be_read_is_reported_and_nothing_is_sent(Type failure)
    {
        await _picker.UploadFileAsync("part.gcode", () => Task.FromException<Stream>((Exception)Activator.CreateInstance(failure)!));

        var (_, Message) = Assert.Single(_notifications.Errors);
        Assert.Contains("part.gcode", Message);
        Assert.Empty(_commands.Uploads);
        Assert.False(_picker.IsUploading);
    }

    [Fact]
    public async Task A_file_opened_while_an_upload_runs_does_not_cancel_that_upload()
    {
        var printerHasIt = new TaskCompletionSource();
        var cancelled = false;
        _commands.Upload = (_, token) =>
        {
            token.Register(() => cancelled = true);
            return printerHasIt.Task;
        };
        var first = _picker.UploadFileAsync("first.gcode", () => Task.FromResult<Stream>(new MemoryStream([1])));

        await _picker.UploadFileAsync("second.gcode", () => Task.FromResult<Stream>(new MemoryStream([2])));
        printerHasIt.SetResult();
        await first;

        Assert.False(cancelled);
        Assert.Equal(["first.gcode"], _commands.Uploads);
    }

    [Fact]
    public async Task A_file_opened_for_upload_is_sent_under_its_name()
    {
        await _picker.UploadFileAsync("part.gcode", () => Task.FromResult<Stream>(new MemoryStream([1, 2, 3])));

        Assert.Equal(["part.gcode"], _commands.Uploads);
        Assert.Empty(_notifications.Errors);
    }

    [Fact]
    public async Task A_cancelled_upload_is_not_reported_as_a_failure()
    {
        _commands.Upload = (_, _) => Task.FromCanceled(new CancellationToken(canceled: true));

        await _picker.UploadFileCommand.ExecuteAsync(Request());

        Assert.Empty(_notifications.Errors);
        Assert.Empty(_notifications.Successes);
        Assert.False(_picker.IsUploading);
    }
}

/// <summary>An upload that runs on while the user is on another page: the file list opened later still shows it.</summary>
[Collection(UiCollection.Name)]
public class FileUploadOnReturnTests
{
    [Fact]
    public async Task A_file_list_opened_while_an_upload_runs_shows_it_and_reloads_when_it_ends()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var notifications = new NotificationService();
            var printerId = Guid.NewGuid();
            var commands = new PrinterPageTabsTests.FakeCommands();
            var printerHasIt = new TaskCompletionSource();
            var upload = notifications.RunWithProgressAsync("File uploading", "part.gcode", (_, _) => printerHasIt.Task, subject: printerId);

            var reopened = new FilePickerViewModel(printerId, commands, new ByteArrayImageCache(), notifications: notifications);

            Assert.True(reopened.IsUploading);
            Assert.Equal("part.gcode", reopened.UploadingFileName);

            commands.Files.Add(new PrintMetadata("part.gcode", 3, null, null, null));
            printerHasIt.SetResult();
            await upload;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await reopened.LoadDataCommand.ExecutionTask!;

            Assert.False(reopened.IsUploading);
            Assert.Equal("part.gcode", Assert.Single(reopened.Files).Metadata.FileName);
            Assert.Null(notifications.FindProgress(printerId));
        });
    }

    [Fact]
    public async Task A_file_list_opened_before_the_overwrite_question_follows_the_upload_to_its_end()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var notifications = new NotificationService();
            var printerId = Guid.NewGuid();
            var commands = new PrinterPageTabsTests.FakeCommands();
            commands.OnPrinter.Add("part.gcode");
            var answer = new TaskCompletionSource<bool>();
            var printerHasIt = new TaskCompletionSource();
            commands.Upload = (_, _) => printerHasIt.Task;
            var left = new FilePickerViewModel(printerId, commands, new ByteArrayImageCache(), notifications: notifications)
            {
                AskToOverwrite = (_, _) => answer.Task,
            };
            var upload = left.UploadFileCommand.ExecuteAsync(new UploadFileRequest(new MemoryStream([1, 2, 3]), "part.gcode"));
            var reopened = new FilePickerViewModel(printerId, commands, new ByteArrayImageCache(), notifications: notifications);

            answer.SetResult(true);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Equal(["part.gcode", "part.gcode"], commands.Uploads);
            Assert.True(reopened.IsUploading);

            printerHasIt.SetResult();
            await upload;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await reopened.LoadDataCommand.ExecutionTask!;

            Assert.False(reopened.IsUploading);
        });
    }

    [Fact]
    public async Task Cancelling_an_upload_closes_the_overwrite_question_and_sends_nothing()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var commands = new PrinterPageTabsTests.FakeCommands();
            commands.OnPrinter.Add("part.gcode");
            var picker = new FilePickerViewModel(Guid.NewGuid(), commands, new ByteArrayImageCache());
            var window = new Avalonia.Controls.Window { Width = 600, Height = 400 };
            DialogManager.SetRegister(window, picker);
            window.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            var upload = picker.UploadFileCommand.ExecuteAsync(new UploadFileRequest(new MemoryStream([1, 2, 3]), "part.gcode"));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var layer = Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(window)!;
            Assert.Single(layer.Children.OfType<OctaGrid.Client.Controls.Dialogs.OverlayDialog>());

            picker.UploadFileCommand.Cancel();
            await upload;

            Assert.Empty(layer.Children.OfType<OctaGrid.Client.Controls.Dialogs.OverlayDialog>());
            Assert.Null(commands.Uploaded);
            Assert.False(picker.IsUploading);
            window.Close();
        });
    }

    [Fact]
    public async Task A_file_list_that_was_left_does_not_reload_when_the_upload_ends()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var notifications = new NotificationService();
            var printerId = Guid.NewGuid();
            var commands = new PrinterPageTabsTests.FakeCommands();
            var printerHasIt = new TaskCompletionSource();
            var upload = notifications.RunWithProgressAsync("File uploading", "part.gcode", (_, _) => printerHasIt.Task, subject: printerId);
            var left = new FilePickerViewModel(printerId, commands, new ByteArrayImageCache(), notifications: notifications);

            left.StopFollowingUpload();
            printerHasIt.SetResult();
            await upload;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Equal(0, commands.FileRequests);
        });
    }
}
