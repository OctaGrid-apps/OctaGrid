using OctaGrid.Client.Contracts;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>Writing a printer export to the file the user chose, and what a failure leaves behind.</summary>
public class PrinterExportTests
{
    private readonly PrinterPageTabsTests.RecordingNotifications _notifications = new();
    private readonly ExportingClient _client = new();

    private PrinterListViewModel List() => new(
        _client,
        _notifications,
        new ApplicationState(new InMemorySettingsStore()) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab" } },
        new DesignPrinterCommandsClient());

    private static readonly ExportPrinterProfilesRequest Request = new([Guid.NewGuid()]);

    [Fact]
    public async Task A_file_that_cannot_be_opened_is_left_as_it_was()
    {
        var deleted = false;
        var target = new FileSaveTarget(
            () => throw new IOException("The file is in use."),
            () =>
            {
                deleted = true;
                return Task.CompletedTask;
            });

        await List().WriteExportAsync(Request, target, CancellationToken.None);

        Assert.False(deleted);
        Assert.Equal("Printers not exported", Assert.Single(_notifications.Errors).Title);
    }

    [Fact]
    public async Task A_file_the_export_emptied_and_could_not_finish_is_removed()
    {
        _client.Failure = new NotFoundException("The printer is gone.");
        var deleted = false;
        var target = new FileSaveTarget(
            () => Task.FromResult<Stream>(new MemoryStream()),
            () =>
            {
                deleted = true;
                return Task.CompletedTask;
            });

        await List().WriteExportAsync(Request, target, CancellationToken.None);

        Assert.True(deleted);
        Assert.Equal("The printer is gone.", Assert.Single(_notifications.Errors).Message);
    }

    [Fact]
    public async Task A_finished_export_is_kept_and_reported()
    {
        var deleted = false;
        var written = new MemoryStream();
        var target = new FileSaveTarget(
            () => Task.FromResult<Stream>(written),
            () =>
            {
                deleted = true;
                return Task.CompletedTask;
            });

        await List().WriteExportAsync(Request, target, CancellationToken.None);

        Assert.False(deleted);
        Assert.Equal("Printers exported", Assert.Single(_notifications.Successes).Title);
    }

    private sealed class ExportingClient : IPrintersClient
    {
        public AppException? Failure { get; set; }

        public Task ExportPrinterProfilesAsync(Guid workspaceId, ExportPrinterProfilesRequest request, Stream destination, CancellationToken cancellationToken) =>
            Failure is { } failure ? Task.FromException(failure) : destination.WriteAsync("{}"u8.ToArray(), cancellationToken).AsTask();

        public Task<PrinterResponse> CreatePrinterAsync(Guid workspaceId, CreatePrinterRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeletePrinterAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterResponse> GetPrinterAsync(Guid workspaceId, Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PrinterResponse>> GetPrintersListAsync(Guid workspaceId, GetPrintersQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PrinterResponse>> ImportPrinterProfilesAsync(Guid workspaceId, ImportPrinterProfilesRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterProfilesFile> ReadPrinterProfilesAsync(Guid workspaceId, Stream content, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetPrinterEnabledAsync(Guid printerId, bool state, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterResponse> UpdateIdentityAsync(Guid printerId, UpdatePrinterIdentityRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterResponse> UpdatePrinterAsync(Guid printerId, UpdatePrinterRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
