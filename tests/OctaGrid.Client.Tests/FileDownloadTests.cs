using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.Tests;

/// <summary>Downloading a file from a printer's Files tab: where it is offered, what is saved, and what a failure leaves.</summary>
public class FileDownloadTests
{
    private readonly PrinterPageTabsTests.RecordingNotifications _notifications = new();

    /// <summary>A target the user chose: it records what was written and whether it was removed again.</summary>
    private sealed class Target
    {
        public MemoryStream Written { get; } = new();

        public bool Opened { get; private set; }

        public bool Deleted { get; private set; }

        public FileSaveTarget Save => new(
            () =>
            {
                Opened = true;
                return Task.FromResult<Stream>(new NonClosingStream(Written));
            },
            () =>
            {
                Deleted = true;
                return Task.CompletedTask;
            });
    }

    // Keeps the bytes readable after the download disposed what it wrote to.
    private sealed class NonClosingStream : MemoryStream
    {
        private readonly Stream _inner;

        public NonClosingStream(Stream inner)
        {
            _inner = inner;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.WriteAsync(buffer, cancellationToken);
    }

    // A connection to the printer that breaks after the first bytes.
    private sealed class BreakingStream : MemoryStream
    {
        private bool _sent;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent)
            {
                throw new IOException("The connection was reset.");
            }

            _sent = true;
            buffer.Span[0] = 7;
            return ValueTask.FromResult(1);
        }
    }

    private (PrinterPageViewModel Page, PrinterPageTabsTests.FakeCommands Commands) PageWithFile(
        ConnectorCapabilities capabilities = ConnectorCapabilities.Files | ConnectorCapabilities.FileDownload)
    {
        var (page, commands, _) = PrinterPageTabsTests.Create(capabilities, _notifications);
        commands.Files.Add(new PrintMetadata("benchy.gcode", 3, "PLA", 0.4, 60));
        page.SelectedTabIndex = (int)PrinterPageTab.Files;
        return (page, commands);
    }

    [Theory]
    [InlineData(ConnectorCapabilities.Files | ConnectorCapabilities.FileDownload, true)]
    [InlineData(ConnectorCapabilities.Files, false)]
    public void Download_is_offered_only_when_the_printers_connector_can_send_files(ConnectorCapabilities capabilities, bool offered)
    {
        var (page, _) = PageWithFile(capabilities);

        Assert.Equal(offered, Assert.Single(page.FileRows).CanDownload);
    }

    [Fact]
    public async Task The_file_from_the_printer_is_saved_where_the_user_chose_and_reported()
    {
        var (page, commands) = PageWithFile();
        var asked = new List<string>();
        commands.Open = (name, _) =>
        {
            asked.Add(name);
            return Task.FromResult<Stream>(new MemoryStream([1, 2, 3]));
        };
        var target = new Target();

        await page.FileRows[0].DownloadCommand.ExecuteAsync(target.Save);

        Assert.Equal(["benchy.gcode"], asked);
        Assert.Equal(new byte[] { 1, 2, 3 }, target.Written.ToArray());
        Assert.False(target.Deleted);
        Assert.Equal("benchy.gcode", Assert.Single(_notifications.Successes).Message);
        Assert.Empty(_notifications.Errors);
    }

    [Fact]
    public async Task A_file_the_printer_cannot_send_leaves_the_users_file_alone_and_says_why()
    {
        var (page, commands) = PageWithFile();
        commands.Open = (_, _) => throw new NotFoundException("'benchy.gcode' is not on the printer.");
        var target = new Target();

        await page.FileRows[0].DownloadCommand.ExecuteAsync(target.Save);

        Assert.False(target.Opened);
        var error = Assert.Single(_notifications.Errors);
        Assert.Equal("File not downloaded", error.Title);
        Assert.Equal("'benchy.gcode' is not on the printer.", error.Message);
    }

    [Fact]
    public async Task A_download_that_breaks_halfway_removes_the_part_it_saved()
    {
        var (page, commands) = PageWithFile();
        commands.Open = (_, _) => Task.FromResult<Stream>(new BreakingStream());
        var target = new Target();

        await page.FileRows[0].DownloadCommand.ExecuteAsync(target.Save);

        Assert.True(target.Deleted);
        Assert.Equal("File not downloaded", Assert.Single(_notifications.Errors).Title);
        Assert.Empty(_notifications.Successes);
    }

    [Fact]
    public async Task A_cancelled_download_is_not_reported_as_a_failure()
    {
        var (page, commands) = PageWithFile();
        commands.Open = (_, _) => throw new OperationCanceledException();

        await page.FileRows[0].DownloadCommand.ExecuteAsync(new Target().Save);

        Assert.Empty(_notifications.Errors);
        Assert.Empty(_notifications.Successes);
    }
}
