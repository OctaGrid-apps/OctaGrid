using System.Collections.Concurrent;
using OctaGrid.Agent.Core;
using OctaGrid.Agent.Core.Connectors;
using OctaGrid.Agent.Core.Extensions;
using OctaGrid.Agent.Core.Link;
using OctaGrid.Application.Agents;
using OctaGrid.Client.Local;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Testing;

namespace OctaGrid.Client.Desktop.Tests;

/// <summary>Local mode's link keeps the deadlines of <see cref="IAgentLink"/>, also for a connector that ignores its token.</summary>
public sealed class InProcessAgentLinkTests : IAsyncDisposable
{
    private static readonly Guid AgentId = Guid.NewGuid();

    private readonly StuckConnector _connector = new();
    private readonly AgentRequestDispatcher _dispatcher;
    private readonly AgentDownloads _downloads;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "octagrid-tests", "in-process-link", Guid.NewGuid().ToString("N"));
    private readonly InProcessAgentLink _link;
    private readonly ManualTimeProvider _time = new();
    private readonly AgentUploads _uploads;
    private readonly AgentWorker _worker;

    public InProcessAgentLinkTests()
    {
        _worker = new AgentWorker(
            new ExtensionManager(new ConnectorRegistry().Add(_connector), new NoStates(), extensionsRoot: Path.Combine(_folder, "extensions")),
            connectorDataRoot: Path.Combine(_folder, "connectors"));
        _uploads = new AgentUploads(Path.Combine(_folder, "uploads"));
        _downloads = new AgentDownloads(Path.Combine(_folder, "downloads"));
        _dispatcher = new AgentRequestDispatcher(_worker, _uploads, _downloads, new AgentNotificationHub());
        var agent = new LocalAgent();
        agent.Set(AgentId);
        _link = new InProcessAgentLink(_dispatcher, agent, _time);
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

    [Fact]
    public async Task A_print_command_a_connector_never_answers_ends_as_unconfirmed()
    {
        var token = TestContext.Current.CancellationToken;
        var printer = new PrinterProfile(Guid.NewGuid(), _connector.Descriptor.Id, new Dictionary<string, string>());
        await _link.SendAsync(AgentId, new ApplyPrinterProfilesRequest([printer]), token);
        var request = new PausePrintRequest(printer.PrinterId);
        var call = _link.SendAsync(AgentId, request, token);
        await _connector.Paused.WaitAsync(TimeSpan.FromSeconds(30), token);

        _time.Advance(TimeSpan.FromMinutes(12));

        await Assert.ThrowsAsync<UnconfirmedCommandException>(() => call.WaitAsync(TimeSpan.FromSeconds(30), token));
    }

    [Fact]
    public async Task A_connector_that_blocks_its_thread_does_not_keep_the_call()
    {
        var token = TestContext.Current.CancellationToken;
        var printer = new PrinterProfile(Guid.NewGuid(), _connector.Descriptor.Id, new Dictionary<string, string>());
        await _link.SendAsync(AgentId, new ApplyPrinterProfilesRequest([printer]), token);
        using var released = new ManualResetEventSlim();
        _connector.PauseBlocks = released;

        try
        {
            // On its own thread, so a link that runs the connector on the caller's thread fails the test instead of hanging it.
            var armed = _time.NextTimerCreated();
            var call = Task.Run(() => _link.SendAsync(AgentId, new PausePrintRequest(printer.PrinterId), token), token);
            await _connector.Paused.WaitAsync(TimeSpan.FromSeconds(30), token);
            await armed.WaitAsync(TimeSpan.FromSeconds(30), token);

            _time.Advance(TimeSpan.FromMinutes(12));

            await Assert.ThrowsAsync<UnconfirmedCommandException>(() => call.WaitAsync(TimeSpan.FromSeconds(30), token));
        }
        finally
        {
            released.Set();
        }
    }

    [Fact]
    public async Task Console_commands_sent_one_after_another_reach_the_printer_in_that_order()
    {
        var token = TestContext.Current.CancellationToken;
        var printer = new PrinterProfile(Guid.NewGuid(), _connector.Descriptor.Id, new Dictionary<string, string>());
        await _link.SendAsync(AgentId, new ApplyPrinterProfilesRequest([printer]), token);

        // The console sends without waiting for the answer to the command before.
        var first = _link.SendAsync(AgentId, new SendConsoleCommandRequest(printer.PrinterId, "G91"), token);
        var receivedAfterFirst = _connector.Commands.ToArray();
        var second = _link.SendAsync(AgentId, new SendConsoleCommandRequest(printer.PrinterId, "G1 Z10"), token);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30), token);

        Assert.Equal(["G91"], receivedAfterFirst);
        Assert.Equal(["G91", "G1 Z10"], _connector.Commands);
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

    private sealed class StuckConnector : IConnector, IPrinterSession, IPrintControl, IConsoleInput
    {
        private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<string> Commands { get; } = new();

        public Task Paused => _paused.Task;

        public ManualResetEventSlim? PauseBlocks { get; set; }

        public ConnectorDescriptor Descriptor { get; } =
            new("acme.stuck", "Stuck", "1.0.0", "Acme", ConnectorCapabilities.PrintControl, []);

        public IPrinterSession CreateSession(PrinterProfile profile, IConnectorContext context) => this;

        public Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ConnectionTestResult.Ok());

        public Task PausePrintAsync(CancellationToken cancellationToken)
        {
            _paused.TrySetResult();
            PauseBlocks?.Wait(CancellationToken.None);
            return new TaskCompletionSource().Task;
        }

        public Task SendCommandAsync(string command, CancellationToken cancellationToken)
        {
            Commands.Enqueue(command);
            return Task.CompletedTask;
        }

        public Task StartPrintAsync(string fileName, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ResumePrintAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopPrintAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
