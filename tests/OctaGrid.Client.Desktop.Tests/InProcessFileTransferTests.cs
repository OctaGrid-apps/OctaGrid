using System.Collections.Concurrent;
using OctaGrid.Agent.Core;
using OctaGrid.Agent.Core.Connectors;
using OctaGrid.Agent.Core.Extensions;
using OctaGrid.Agent.Core.Link;
using OctaGrid.Application.Agents;
using OctaGrid.Client.Local;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Requests;

namespace OctaGrid.Client.Desktop.Tests;

/// <summary>Files cross from the backend to a printer and back unchanged, though their pieces travel side by side.</summary>
public sealed class InProcessFileTransferTests : IAsyncDisposable
{
    private static readonly Guid AgentId = Guid.NewGuid();

    private readonly AgentRequestDispatcher _dispatcher;
    private readonly AgentDownloads _downloads;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "octagrid-tests", "in-process-transfer", Guid.NewGuid().ToString("N"));
    private readonly InProcessAgentLink _link;
    private readonly StoringConnector _printer = new();
    private readonly AgentUploads _uploads;
    private readonly AgentWorker _worker;

    public InProcessFileTransferTests()
    {
        _worker = new AgentWorker(
            new ExtensionManager(new ConnectorRegistry().Add(_printer), new NoStates(), extensionsRoot: Path.Combine(_folder, "extensions")),
            connectorDataRoot: Path.Combine(_folder, "connectors"));
        _uploads = new AgentUploads(Path.Combine(_folder, "uploads"));
        _downloads = new AgentDownloads(Path.Combine(_folder, "downloads"));
        _dispatcher = new AgentRequestDispatcher(_worker, _uploads, _downloads, new AgentNotificationHub());
        var agent = new LocalAgent();
        agent.Set(AgentId);
        _link = new InProcessAgentLink(_dispatcher, agent);
    }

    public async ValueTask DisposeAsync()
    {
        _dispatcher.Dispose();
        _uploads.Dispose();
        _downloads.Dispose();
        await _worker.DisposeAsync();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(AgentUploads.MaxChunkSize)]
    [InlineData((40 * AgentUploads.MaxChunkSize) + 123)]
    public async Task A_file_sent_to_a_printer_and_read_back_is_unchanged(int length)
    {
        var token = TestContext.Current.CancellationToken;
        var content = new byte[length];
        new Random(1).NextBytes(content);
        var printer = new PrinterProfile(Guid.NewGuid(), _printer.Descriptor.Id, new Dictionary<string, string>());
        await _link.SendAsync(AgentId, new ApplyPrinterProfilesRequest([printer]), token);

        var uploadId = await _link.UploadAsync(AgentId, new MemoryStream(content), token);
        await _link.SendAsync(AgentId, new StorePrinterFileRequest(printer.PrinterId, uploadId, "part.gcode"), token);
        using var copy = new MemoryStream();
        await using (var download = await _link.DownloadAsync(AgentId, new DownloadPrinterFileRequest(printer.PrinterId, "part.gcode"), token))
        {
            await download.CopyToAsync(copy, token);
        }

        Assert.Equal(content, _printer.Files["part.gcode"]);
        Assert.Equal(content, copy.ToArray());
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "uploads")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "downloads")));
    }

    private sealed class NoStates : IExtensionStateStore
    {
        public IReadOnlySet<string> LoadDisabled() => new HashSet<string>();

        public void SaveDisabled(IReadOnlyCollection<string> disabledIds)
        {
        }

        public IReadOnlyDictionary<string, string> LoadTrusted() => new Dictionary<string, string>();

        public void SaveTrusted(IReadOnlyDictionary<string, string> trusted)
        {
        }
    }

    private sealed class StoringConnector : IConnector, IPrinterSession, IFileStorage, IFileDownload
    {
        public ConcurrentDictionary<string, byte[]> Files { get; } = new();

        public ConnectorDescriptor Descriptor { get; } = new(
            "acme.storing", "Storing", "1.0.0", "Acme", ConnectorCapabilities.Files | ConnectorCapabilities.FileDownload, []);

        public IPrinterSession CreateSession(PrinterProfile profile, IConnectorContext context) => this;

        public Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ConnectionTestResult.Ok());

        public Task<IReadOnlyList<PrintMetadata>> ListFilesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PrintMetadata>>([]);

        public async Task UploadFileAsync(Stream content, string fileName, CancellationToken cancellationToken)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, cancellationToken);
            Files[fileName] = copy.ToArray();
        }

        public Task DeleteFileAsync(string fileName, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task DownloadFileAsync(string fileName, Stream destination, CancellationToken cancellationToken) =>
            await destination.WriteAsync(Files[fileName], cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
