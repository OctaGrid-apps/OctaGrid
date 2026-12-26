using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Services;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Library;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Tests;

/// <summary>Sending a library file to a printer: which printers may receive it, and what reaches the agent.</summary>
public sealed class LibrarySendTests : IDisposable
{
    private const string ConnectorId = "octagrid.bambu-mqtt";

    private readonly AgentLinkFixture _fixture = new();
    private readonly TempLibraryFolder _folder = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _fixture.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public async Task Send_ToAPrinterWhoseConnectorTakesTheFile_UploadsItToThePrinterAndReturnsItsName()
    {
        AcceptUploads(".gcode");
        var printer = await _fixture.CreatePrinter(agentId: _fixture.AgentId);
        var file = await AddFile("part.gcode");

        var name = await Send(file.Id, printer.Id);

        Assert.Equal("part.gcode", name);
        var (AgentId, Request) = Assert.Single(_fixture.Link.Sent, s => s.Request is StorePrinterFileRequest);
        Assert.Equal(_fixture.AgentId, AgentId);
        var request = Assert.IsType<StorePrinterFileRequest>(Request);
        Assert.Equal(printer.Id, request.PrinterId);
        Assert.Equal("part.gcode", request.FileName);
    }

    [Fact]
    public async Task Send_NeverTransfersThePrintersFileList()
    {
        AcceptUploads(".gcode");
        var printer = await _fixture.CreatePrinter(agentId: _fixture.AgentId);
        var file = await AddFile("part.gcode");

        await Send(file.Id, printer.Id);

        Assert.DoesNotContain(_fixture.Link.Sent, s => s.Request is ListPrinterFilesRequest);
    }

    [Fact]
    public async Task Send_OverAFileOnThePrinter_IsRefusedBeforeAnythingIsUploadedUnlessTheUserAgreed()
    {
        AcceptUploads(".gcode");
        var printer = await _fixture.CreatePrinter(agentId: _fixture.AgentId);
        _fixture.Link.Files.Add(new PrintMetadata("part.gcode", 10, null, null, null));
        var file = await AddFile("part.gcode");

        await Assert.ThrowsAsync<FileExistsException>(() => Send(file.Id, printer.Id));

        Assert.DoesNotContain(_fixture.Link.Sent, s => s.Request is BeginUploadRequest or StorePrinterFileRequest);

        await Send(file.Id, printer.Id, overwrite: true);

        Assert.True(Assert.Single(_fixture.Link.Sent.Select(s => s.Request).OfType<StorePrinterFileRequest>()).Overwrite);
    }

    [Fact]
    public async Task Send_AFileTheConnectorDoesNotTake_IsRefusedAndNothingIsUploaded()
    {
        AcceptUploads(".3mf");
        var printer = await _fixture.CreatePrinter(agentId: _fixture.AgentId);
        var file = await AddFile("part.gcode");

        await Assert.ThrowsAsync<ValidationException>(() => Send(file.Id, printer.Id));

        Assert.DoesNotContain(_fixture.Link.Sent, s => s.Request is BeginUploadRequest or StorePrinterFileRequest);
    }

    [Fact]
    public async Task Send_ToAPrinterWithoutAnAgent_IsRefused()
    {
        AcceptUploads(".gcode");
        var printer = await _fixture.CreatePrinter(agentId: _fixture.AgentId);
        _fixture.UnassignPrinter(printer.Id);
        var file = await AddFile("part.gcode");

        await Assert.ThrowsAsync<ValidationException>(() => Send(file.Id, printer.Id));

        Assert.DoesNotContain(_fixture.Link.Sent, s => s.Request is BeginUploadRequest or StorePrinterFileRequest);
    }

    [Fact]
    public async Task Send_ToAPrinterOfAnotherWorkspace_IsRefused()
    {
        AcceptUploads(".gcode");
        var printer = await CreatePrinterInAnotherWorkspace();
        var file = await AddFile("part.gcode");

        await Assert.ThrowsAsync<ValidationException>(() => Send(file.Id, printer.Id));

        Assert.DoesNotContain(_fixture.Link.Sent, s => s.Request is BeginUploadRequest or StorePrinterFileRequest);
    }

    [Fact]
    public async Task Send_ToAPrinterThatDoesNotExist_IsNotFound()
    {
        var file = await AddFile("part.gcode");

        await Assert.ThrowsAsync<NotFoundException>(() => Send(file.Id, Guid.NewGuid()));
    }

    private void AcceptUploads(params string[] extensions) =>
        _fixture.Link.Connectors.Add(
            new ConnectorDescriptor(ConnectorId, "Printer", "1.0.0", "Acme", ConnectorCapabilities.Files, []) { UploadExtensions = extensions });

    private LibraryService Service(OctaGridContext context)
    {
        var access = TestAccess.For(context);
        var printers = new PrinterCommandsService(access, AgentLinkFixture.Routing(context), _fixture.Secrets(context), _fixture.Link, _fixture.Connectors, new PrintStartRecords(context));
        return _folder.Service(context, printers: printers);
    }

    private async Task<LibraryFileResponse> AddFile(string name)
    {
        await using var context = _fixture.NewContext();
        var service = Service(context);
        var library = await service.GetLibrary(_fixture.UserId, _fixture.WorkspaceId, Token);
        return await service.AddFile(_fixture.UserId, library.RootFolderId, new MemoryStream("G28\n"u8.ToArray()), name, Token);
    }

    private async Task<string> Send(Guid fileId, Guid printerId, bool overwrite = false)
    {
        await using var context = _fixture.NewContext();
        return await Service(context).Send(_fixture.UserId, fileId, printerId, overwrite, Token);
    }

    private async Task<PrinterResponse> CreatePrinterInAnotherWorkspace()
    {
        var workspaceId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        await using var context = _fixture.NewContext();
        context.Workspaces.Add(TestData.Workspace(workspaceId, "Other workspace", _fixture.UserId));
        context.Agents.Add(new Agent { Id = agentId, Name = "Other agent", WorkspaceId = workspaceId });
        await context.SaveChangesAsync(Token);

        return await _fixture.Printers(context).Create(
            _fixture.UserId,
            workspaceId,
            new CreatePrinterRequest(
                "Other printer",
                ConnectorId,
                new Dictionary<string, string> { ["url"] = "192.168.1.6" },
                new Dictionary<string, string> { ["apiKey"] = "123456" },
                true,
                agentId),
            Token);
    }
}
