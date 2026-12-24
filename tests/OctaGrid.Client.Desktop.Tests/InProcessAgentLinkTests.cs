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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_stop_begins_only_after_the_print_command_before_it_unless_that_one_blocks(bool goesOn)
    {
        var token = TestContext.Current.CancellationToken;
        var printer = new PrinterProfile(Guid.NewGuid(), _connector.Descriptor.Id, new Dictionary<string, string>());
        await _link.SendAsync(AgentId, new ApplyPrinterProfilesRequest([printer]), token);
        using var released = new ManualResetEventSlim();
        _connector.PauseBlocks = released;

        try
        {
            _ = _link.SendAsync(AgentId, new PausePrintRequest(printer.PrinterId), token);
            await _connector.Paused.WaitAsync(TimeSpan.FromSeconds(30), token);
            var stop = _link.SendAsync(AgentId, new StopPrintRequest(printer.PrinterId), token);
            // The delay only bounds how long a stop that does not wait gets to show it; it cannot fail a correct one.
            await Task.WhenAny(_connector.Stopped, Task.Delay(TimeSpan.FromMilliseconds(300), token));
            Assert.False(_connector.Stopped.IsCompleted);

            if (goesOn)
            {
                released.Set();
            }
            else
            {
                _time.Advance(TimeSpan.FromSeconds(1));
            }

            await stop.WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.True(_connector.Stopped.IsCompleted);
        }
        finally
        {
            released.Set();
        }
    }

    [Fact]
    public async Task Commands_waiting_behind_a_blocked_one_begin_in_the_order_they_were_sent()
    {
        var token = TestContext.Current.CancellationToken;
        // Several printers, because a wrong order comes from a race that one round can win by luck.
        PrinterProfile[] printers = [.. Enumerable.Range(0, 5).Select(_ => new PrinterProfile(Guid.NewGuid(), _connector.Descriptor.Id, new Dictionary<string, string>()))];
        await _link.SendAsync(AgentId, new ApplyPrinterProfilesRequest(printers), token);
        using var released = new ManualResetEventSlim();
        _connector.PauseBlocks = released;

        try
        {
            foreach (var printer in printers)
            {
                _connector.Begun.Clear();
                _ = _link.SendAsync(AgentId, new PausePrintRequest(printer.PrinterId), token);
                Assert.True(await _connector.Pauses.WaitAsync(TimeSpan.FromSeconds(30), token));
                var start = _link.SendAsync(AgentId, new StartPrintRequest(printer.PrinterId, "a.gcode"), token);
                var stop = _link.SendAsync(AgentId, new StopPrintRequest(printer.PrinterId), token);

                _time.Advance(TimeSpan.FromSeconds(1));

                await Task.WhenAll(start, stop).WaitAsync(TimeSpan.FromSeconds(30), token);
                Assert.Equal(["start", "stop"], _connector.Begun);
            }
        }
        finally
        {
            released.Set();
        }
    }

    [Fact]
    public async Task A_stop_does_not_overtake_a_start_that_gets_no_thread_for_longer_than_the_limit()
    {
        var token = TestContext.Current.CancellationToken;
        var printer = new PrinterProfile(Guid.NewGuid(), _connector.Descriptor.Id, new Dictionary<string, string>());
        await _link.SendAsync(AgentId, new ApplyPrinterProfilesRequest([printer]), token);
        var agent = new LocalAgent();
        agent.Set(AgentId);
        var threads = new HeldThreads();
        var link = new InProcessAgentLink(_dispatcher, agent, _time, threads: threads);

        var start = link.SendAsync(AgentId, new StartPrintRequest(printer.PrinterId, "a.gcode"), token);
        var stop = link.SendAsync(AgentId, new StopPrintRequest(printer.PrinterId), token);
        _time.Advance(TimeSpan.FromSeconds(1));
        var waiting = threads.Waiting;
        threads.Release();
        await Task.WhenAll(start, stop).WaitAsync(TimeSpan.FromSeconds(30), token);

        Assert.Equal(1, waiting);
        Assert.Equal(["start", "stop"], _connector.Begun);
    }

    [Fact]
    public async Task An_answer_ends_the_deadline_while_the_callers_queue_is_busy()
    {
        var token = TestContext.Current.CancellationToken;
        var printer = new PrinterProfile(Guid.NewGuid(), _connector.Descriptor.Id, new Dictionary<string, string>());
        await _link.SendAsync(AgentId, new ApplyPrinterProfilesRequest([printer]), token);
        var agent = new LocalAgent();
        agent.Set(AgentId);
        var time = new DeadlineTime();
        var link = new InProcessAgentLink(_dispatcher, agent, time);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _connector.ResumeAnswer = answer.Task;
        var queue = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
        using var released = new ManualResetEventSlim();
        var busy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var call = OnQueue(() => link.SendAsync(AgentId, new ResumePrintRequest(printer.PrinterId), token));
        var blocking = OnQueue(() =>
        {
            busy.SetResult();
            released.Wait(token);
            return Task.CompletedTask;
        });

        try
        {
            await busy.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            answer.SetResult();

            await time.Ended.WaitAsync(TimeSpan.FromSeconds(30), token);
        }
        finally
        {
            released.Set();
        }

        await blocking;
        await call.WaitAsync(TimeSpan.FromSeconds(30), token);

        Task OnQueue(Func<Task> work) =>
            Task.Factory.StartNew(work, token, TaskCreationOptions.DenyChildAttach, queue).Unwrap();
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

    /// <summary>A clock that stands still and tells when a print command's deadline is no longer waited for.</summary>
    private sealed class DeadlineTime : TimeProvider
    {
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Ended => _ended.Task;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            new StoppedTimer(dueTime == TimeSpan.FromMinutes(12) ? _ended : null);

        private sealed class StoppedTimer : ITimer
        {
            private readonly TaskCompletionSource? _ended;

            public StoppedTimer(TaskCompletionSource? ended)
            {
                _ended = ended;
            }

            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() => _ended?.TrySetResult();

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>Gives no work a thread before it is released.</summary>
    private sealed class HeldThreads : TaskScheduler
    {
        private readonly Lock _gate = new();
        private readonly List<Task> _held = [];
        private bool _released;

        public int Waiting
        {
            get
            {
                lock (_gate)
                {
                    return _held.Count;
                }
            }
        }

        public void Release()
        {
            Task[] held;
            lock (_gate)
            {
                _released = true;
                held = [.. _held];
                _held.Clear();
            }

            foreach (var task in held)
            {
                TryExecuteTask(task);
            }
        }

        protected override void QueueTask(Task task)
        {
            lock (_gate)
            {
                if (!_released)
                {
                    _held.Add(task);
                    return;
                }
            }

            ThreadPool.QueueUserWorkItem(_ => TryExecuteTask(task));
        }

        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

        protected override IEnumerable<Task> GetScheduledTasks() => [];
    }

    private sealed class StuckConnector : IConnector, IPrinterSession, IPrintControl, IConsoleInput
    {
        private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<string> Begun { get; } = new();

        public ConcurrentQueue<string> Commands { get; } = new();

        public Task ResumeAnswer { get; set; } = Task.CompletedTask;

        public Task Paused => _paused.Task;

        /// <summary>Released each time the connector is told to pause.</summary>
        public SemaphoreSlim Pauses { get; } = new(0);

        public Task Stopped => _stopped.Task;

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
            Pauses.Release();
            PauseBlocks?.Wait(CancellationToken.None);
            return new TaskCompletionSource().Task;
        }

        public Task SendCommandAsync(string command, CancellationToken cancellationToken)
        {
            Commands.Enqueue(command);
            return Task.CompletedTask;
        }

        public Task StartPrintAsync(string fileName, CancellationToken cancellationToken)
        {
            Begun.Enqueue("start");
            return Task.CompletedTask;
        }

        public Task ResumePrintAsync(CancellationToken cancellationToken) => ResumeAnswer;

        public Task StopPrintAsync(CancellationToken cancellationToken)
        {
            Begun.Enqueue("stop");
            _stopped.TrySetResult();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
