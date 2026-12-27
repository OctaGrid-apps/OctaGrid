using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Agent.Core.Connectors;
using OctaGrid.Agent.Core.Extensions;
using OctaGrid.Agent.Core.Files;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Extensions;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Agent.Core.Tests;

public class AgentWorkerTests
{

    private static (TestWorker Worker, FakeConnector Connector, List<FakeSession> Sessions, InMemoryStateStore Store) Create(
        params PrinterProfile[] profiles)
    {
        var sessions = new List<FakeSession>();
        var connector = new FakeConnector("acme.fake", _ =>
        {
            var session = new FakeSession();
            sessions.Add(session);
            return session;
        });
        var store = new InMemoryStateStore();
        var extensions = new ExtensionManager(new ConnectorRegistry().Add(connector), store);
        return (new TestWorker(new FakeTelemetry(), () => profiles, extensions), connector, sessions, store);
    }

    private static Dictionary<string, string> Settings(string url, string? apiKey = null)
    {
        var settings = new Dictionary<string, string> { ["url"] = url };
        if (apiKey is not null)
        {
            settings["apiKey"] = apiKey;
        }

        return settings;
    }

    private static PrinterProfile Printer(string connectorId = "acme.fake") =>
        new(Guid.NewGuid(), connectorId, new Dictionary<string, string> { ["url"] = "10.0.0.1" });

    private sealed class MutableProfiles
    {
        public List<PrinterProfile> Profiles { get; } = [];
    }

    [Fact]
    public async Task What_a_session_reports_is_kept_as_history_until_the_printer_is_deleted()
    {
        var sessions = new List<FakeSession>();
        var connector = new FakeConnector("acme.fake", _ =>
        {
            var session = new FakeSession();
            sessions.Add(session);
            return session;
        });
        var printer = Printer();
        var profiles = new MutableProfiles { Profiles = { printer } };
        var worker = new TestWorker(
            new FakeTelemetry(), () => profiles.Profiles.ToList(), new ExtensionManager(new ConnectorRegistry().Add(connector), new InMemoryStateStore()));

        await worker.PushProfilesAsync(CancellationToken.None);
        await sessions[0].Started;
        sessions[0].Telemetry!.Send(new PrinterTelemetry(printer.PrinterId) { State = UniversalPrinterState.Printing });

        var page = worker.GetPrinterEvents(printer.PrinterId, null, 10);
        Assert.Equal("State changed to Printing.", Assert.Single(page.Events).Message);

        profiles.Profiles.Clear();
        await worker.PushProfilesAsync(CancellationToken.None);

        Assert.Empty(worker.GetPrinterEvents(printer.PrinterId, null, 10).Events);
        await worker.DisposeAsync();
    }

    private static (AgentWorker Worker, List<FakeSession> Sessions) WithFileCache(string cacheRoot)
    {
        var sessions = new List<FakeSession>();
        var connector = new FakeConnector("acme.fake", _ =>
        {
            var session = new FakeSession();
            sessions.Add(session);
            return session;
        });
        var extensions = new ExtensionManager(new ConnectorRegistry().Add(connector), new InMemoryStateStore());
        return (new AgentWorker(extensions, fileCache: new PrinterFileCache(cacheRoot)), sessions);
    }

    private static string CacheRoot() =>
        Path.Combine(Path.GetTempPath(), "octagrid-file-cache-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task A_disabled_printer_keeps_its_file_cache_and_a_deleted_one_loses_it()
    {
        var root = CacheRoot();
        var (worker, _) = WithFileCache(root);
        var printer = Printer();
        var folder = Path.Combine(root, printer.PrinterId.ToString("N"));
        var ct = CancellationToken.None;
        try
        {
            await worker.ApplyProfilesAsync([printer], ct);
            await worker.GetPrinterFilesAsync(printer.PrinterId, ct);
            await worker.GetThumbnailAsync(printer.PrinterId, "a.gcode", ct);

            await worker.ApplyProfilesAsync([], [printer.PrinterId], ct);
            Assert.True(Directory.Exists(folder));

            await worker.ApplyProfilesAsync([], [], ct);
            Assert.False(Directory.Exists(folder));
        }
        finally
        {
            await worker.DisposeAsync();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task The_job_OctaGrid_started_shows_its_kept_picture_without_asking_the_printer()
    {
        var root = CacheRoot();
        var (worker, sessions) = WithFileCache(root);
        var printer = Printer();
        var ct = CancellationToken.None;
        try
        {
            await worker.ApplyProfilesAsync([printer], ct);
            await sessions[0].Started;
            await worker.StartPrintJobAsync(printer.PrinterId, "a.gcode", null, ct);
            var telemetry = new PrinterTelemetry(printer.PrinterId) { State = UniversalPrinterState.Printing };
            telemetry.PrintStatus.FileName = "a";
            sessions[0].Telemetry!.Send(telemetry);

            var picture = await worker.GetThumbnailAsync(printer.PrinterId, "a", ct);

            Assert.Equal([9], picture?.Data);
            Assert.Equal(["start:a.gcode", "thumb:a.gcode"], sessions[0].Calls);
        }
        finally
        {
            await worker.DisposeAsync();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task A_kept_picture_is_not_shown_for_a_job_the_printer_is_not_running()
    {
        var root = CacheRoot();
        var (worker, sessions) = WithFileCache(root);
        var printer = Printer();
        var ct = CancellationToken.None;
        try
        {
            await worker.ApplyProfilesAsync([printer], ct);
            await sessions[0].Started;
            await worker.StartPrintJobAsync(printer.PrinterId, "a.gcode", null, ct);
            var telemetry = new PrinterTelemetry(printer.PrinterId) { State = UniversalPrinterState.Printing };
            telemetry.PrintStatus.FileName = "b";
            sessions[0].Telemetry!.Send(telemetry);

            await worker.GetThumbnailAsync(printer.PrinterId, "a", ct);

            // Asked of the printer, not answered from the picture of a job that is not running.
            Assert.Equal(["start:a.gcode", "thumb:a.gcode", "thumb:a"], sessions[0].Calls);
        }
        finally
        {
            await worker.DisposeAsync();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, false)]
    public async Task A_history_picture_is_the_kept_plate_only_when_kept_around_the_jobs_start(int hoursAfterKept, bool kept)
    {
        var root = CacheRoot();
        var (worker, sessions) = WithFileCache(root);
        var printer = Printer();
        var ct = CancellationToken.None;
        try
        {
            await worker.ApplyProfilesAsync([printer], ct);
            await sessions[0].Started;
            await worker.StartPrintJobAsync(printer.PrinterId, "a.gcode", null, ct);
            var telemetry = new PrinterTelemetry(printer.PrinterId) { State = UniversalPrinterState.Printing };
            telemetry.PrintStatus.FileName = "a";
            sessions[0].Telemetry!.Send(telemetry);

            // A start long after the picture was kept is another print of a file of the same name.
            await worker.GetPrintJobPictureAsync(printer.PrinterId, "a", DateTimeOffset.UtcNow.AddHours(hoursAfterKept), ct);

            string[] printerReads = kept ? [] : ["thumb:a"];
            Assert.Equal(["start:a.gcode", "thumb:a.gcode", .. printerReads], sessions[0].Calls);
        }
        finally
        {
            await worker.DisposeAsync();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("a.gcode", true)]
    [InlineData("b.gcode", false)]
    public async Task A_history_picture_is_read_from_the_printer_and_only_for_the_file_it_reports(string reported, bool read)
    {
        var root = CacheRoot();
        var (worker, sessions) = WithFileCache(root);
        var printer = Printer();
        var ct = CancellationToken.None;
        try
        {
            await worker.ApplyProfilesAsync([printer], ct);
            await sessions[0].Started;
            await worker.GetPrinterFilesAsync(printer.PrinterId, ct);
            await worker.GetThumbnailAsync(printer.PrinterId, "a.gcode", ct);
            var telemetry = new PrinterTelemetry(printer.PrinterId) { State = UniversalPrinterState.Printing };
            telemetry.PrintStatus.FileName = reported;
            sessions[0].Telemetry!.Send(telemetry);

            var picture = await worker.GetPrintJobPictureAsync(printer.PrinterId, "a.gcode", DateTimeOffset.UtcNow, ct);

            // Never the cached entry, which may describe an older file of the same name.
            string[] printerReads = read ? ["thumb:a.gcode"] : [];
            Assert.Equal(["list", "thumb:a.gcode", .. printerReads], sessions[0].Calls);
            Assert.Equal(read, picture is not null);
        }
        finally
        {
            await worker.DisposeAsync();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task The_current_print_jobs_thumbnail_is_read_from_the_printer_not_the_file_cache()
    {
        var root = CacheRoot();
        var (worker, sessions) = WithFileCache(root);
        var printer = Printer();
        var ct = CancellationToken.None;
        try
        {
            await worker.ApplyProfilesAsync([printer], ct);
            await sessions[0].Started;
            await worker.GetPrinterFilesAsync(printer.PrinterId, ct);
            await worker.GetThumbnailAsync(printer.PrinterId, "a.gcode", ct);

            // The file may have been replaced since the listing the cache knows it from.
            var telemetry = new PrinterTelemetry(printer.PrinterId) { State = UniversalPrinterState.Printing };
            telemetry.PrintStatus.FileName = "a.gcode";
            sessions[0].Telemetry!.Send(telemetry);
            await worker.GetThumbnailAsync(printer.PrinterId, "a.gcode", ct);

            Assert.Equal(["list", "thumb:a.gcode", "thumb:a.gcode"], sessions[0].Calls);
        }
        finally
        {
            await worker.DisposeAsync();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Events_are_announced_to_whoever_subscribed_with_the_printer_they_belong_to()
    {
        var sessions = new List<FakeSession>();
        var connector = new FakeConnector("acme.fake", _ =>
        {
            var session = new FakeSession();
            sessions.Add(session);
            return session;
        });
        var printer = Printer();
        var worker = new TestWorker(
            new FakeTelemetry(), () => [printer], new ExtensionManager(new ConnectorRegistry().Add(connector), new InMemoryStateStore()));
        var announced = new List<PrinterEventRecorded>();
        worker.EventRecorded += announced.Add;

        await worker.PushProfilesAsync(CancellationToken.None);
        await sessions[0].Started;
        sessions[0].Telemetry!.Send(new PrinterTelemetry(printer.PrinterId) { State = UniversalPrinterState.Paused });

        var notice = Assert.Single(announced);
        Assert.Equal(printer.PrinterId, notice.PrinterId);
        Assert.Equal(worker.GetPrinterEvents(printer.PrinterId, null, 10).HistoryId, notice.HistoryId);

        worker.EventRecorded -= announced.Add;
        sessions[0].Telemetry!.Send(new PrinterTelemetry(printer.PrinterId) { State = UniversalPrinterState.Printing });

        Assert.Single(announced);
        await worker.DisposeAsync();
    }

    [Fact]
    public async Task Resolves_from_the_container_the_way_the_app_registers_it()
    {
        var connector = new FakeConnector("acme.fake", _ => new MinimalSession());
        var services = new ServiceCollection();
        services.AddSingleton(new ConnectorRegistry().Add(connector));
        services.AddSingleton<IExtensionStateStore, InMemoryStateStore>();
        services.AddSingleton<ExtensionManager>();
        services.AddSingleton<AgentWorker>();
        await using var provider = services.BuildServiceProvider();

        var worker = provider.GetRequiredService<AgentWorker>();

        Assert.Equal(["acme.fake"], worker.ConnectorDescriptors.Select(d => d.Id));
    }

    [Fact]
    public async Task Connection_test_for_an_unknown_connector_fails_with_a_message()
    {
        var (worker, _, _, _) = Create();

        var result = await worker.TestConnectionAsync("acme.missing", Settings("10.0.0.1"), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("acme.missing", result.Error);
    }

    [Fact]
    public async Task Connection_test_uses_the_connector_from_the_registry()
    {
        var (worker, connector, _, _) = Create();

        var result = await worker.TestConnectionAsync("acme.fake", Settings("10.0.0.1", "key"), CancellationToken.None);

        Assert.True(result.Success);
        var profile = Assert.Single(connector.Created);
        Assert.Equal("10.0.0.1", profile.Get("url"));
        Assert.Equal("key", profile.Get("apiKey"));
    }

    [Fact]
    public async Task Printer_sessions_and_connection_tests_keep_connector_data_under_the_configured_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "octagrid-connector-data-tests", Guid.NewGuid().ToString("N"));
        var connector = new FakeConnector("acme.fake", _ => new FakeSession());
        var printer = Printer();
        var worker = new TestWorker(
            new FakeTelemetry(),
            () => [printer],
            new ExtensionManager(new ConnectorRegistry().Add(connector), new InMemoryStateStore()),
            root);
        try
        {
            await worker.PushProfilesAsync(CancellationToken.None);
            await worker.TestConnectionAsync("acme.fake", Settings("10.0.0.1"), CancellationToken.None);

            Assert.Equal(2, connector.Contexts.Count);
            Assert.All(connector.Contexts, c => Assert.StartsWith(root, c.DataDirectory));
        }
        finally
        {
            await worker.DisposeAsync();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Testing_a_saved_printer_uses_the_connector_data_of_that_printer_and_a_new_one_does_not()
    {
        var root = Path.Combine(Path.GetTempPath(), "octagrid-connector-data-tests", Guid.NewGuid().ToString("N"));
        var connector = new FakeConnector("acme.fake", _ => new FakeSession());
        var printer = Printer();
        var worker = new TestWorker(
            new FakeTelemetry(),
            () => [printer],
            new ExtensionManager(new ConnectorRegistry().Add(connector), new InMemoryStateStore()),
            root);
        try
        {
            await worker.PushProfilesAsync(CancellationToken.None);
            await worker.TestConnectionAsync("acme.fake", Settings("10.0.0.1"), CancellationToken.None, printer.PrinterId);
            await worker.TestConnectionAsync("acme.fake", Settings("10.0.0.1"), CancellationToken.None);

            var folders = connector.Contexts.Select(c => c.DataDirectory).ToList();
            Assert.Equal(3, folders.Count);
            Assert.Equal(folders[0], folders[1]);
            Assert.NotEqual(folders[0], folders[2]);
        }
        finally
        {
            await worker.DisposeAsync();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Connection_test_leaves_out_an_empty_api_key()
    {
        var (worker, connector, _, _) = Create();

        await worker.TestConnectionAsync("acme.fake", Settings("10.0.0.1", ""), CancellationToken.None);

        Assert.Null(Assert.Single(connector.Created).Get("apiKey"));
    }

    [Fact]
    public async Task Disabling_an_extension_stops_its_printers_and_hides_it_from_clients()
    {
        var (worker, _, sessions, _) = Create(Printer());
        await worker.PushProfilesAsync(CancellationToken.None);
        var item = Assert.Single(sessions);

        await worker.SetExtensionEnabledAsync("acme.fake", false, CancellationToken.None);

        Assert.True(item.Disposed);
        Assert.Empty(worker.ConnectorDescriptors);
        Assert.Equal(ExtensionState.Disabled, Assert.Single(worker.GetExtensions()).State);
    }

    [Fact]
    public async Task Enabling_an_extension_again_restarts_its_printers()
    {
        var (worker, connector, sessions, _) = Create(Printer());
        await worker.PushProfilesAsync(CancellationToken.None);
        await worker.SetExtensionEnabledAsync("acme.fake", false, CancellationToken.None);

        await worker.SetExtensionEnabledAsync("acme.fake", true, CancellationToken.None);

        Assert.Equal(2, connector.Created.Count);
        Assert.False(sessions[1].Disposed);
        Assert.Single(worker.ConnectorDescriptors);
        await worker.DisposeAsync();
    }

    [Fact]
    public async Task Stopping_the_agent_waits_for_a_running_change_and_leaves_no_session_behind()
    {
        var token = TestContext.Current.CancellationToken;
        var sessions = new List<SlowToStopSession>();
        var connector = new FakeConnector("acme.fake", _ =>
        {
            var session = new SlowToStopSession();
            sessions.Add(session);
            return session;
        });
        var printer = Printer();
        var changed = printer with { Settings = new Dictionary<string, string> { ["url"] = "10.0.0.2" } };
        var worker = new AgentWorker(new ExtensionManager(new ConnectorRegistry().Add(connector), new InMemoryStateStore()));
        await worker.ApplyProfilesAsync([printer], token);
        var first = Assert.Single(sessions);
        await first.Started.WaitAsync(TimeSpan.FromSeconds(5), token);
        var change = worker.ApplyProfilesAsync([changed], token);
        await first.ToldToStop.WaitAsync(TimeSpan.FromSeconds(5), token);

        var stopped = worker.DisposeAsync().AsTask();
        var stoppedEarly = stopped.IsCompleted;
        first.Release();
        await change.WaitAsync(TimeSpan.FromSeconds(30), token);
        sessions[^1].Release();
        await stopped.WaitAsync(TimeSpan.FromSeconds(30), token);

        Assert.False(stoppedEarly);
        Assert.All(sessions, s => Assert.True(s.Disposed));
    }

    [Fact]
    public async Task Stopping_the_agent_stops_the_other_printers_while_one_still_holds_up_a_change()
    {
        var token = TestContext.Current.CancellationToken;
        var slow = new SlowToStopSession();
        var other = new SlowToStopSession();
        other.Release();
        var otherConnector = new FakeConnector("acme.other", _ => other);
        var registry = new ConnectorRegistry()
            .Add(new FakeConnector("acme.slow", _ => slow))
            .Add(otherConnector);
        var otherPrinter = Printer("acme.other");
        var worker = new AgentWorker(new ExtensionManager(registry, new InMemoryStateStore()));
        await worker.ApplyProfilesAsync([Printer("acme.slow"), otherPrinter], token);
        await slow.Started.WaitAsync(TimeSpan.FromSeconds(30), token);
        var change = worker.ApplyProfilesAsync([otherPrinter], token);
        await slow.ToldToStop.WaitAsync(TimeSpan.FromSeconds(30), token);

        var stopped = worker.DisposeAsync().AsTask();
        await other.Closed.WaitAsync(TimeSpan.FromSeconds(30), token);
        var changeWasRunning = !change.IsCompleted;
        slow.Release();
        await stopped.WaitAsync(TimeSpan.FromSeconds(30), token);

        Assert.True(changeWasRunning);
        // The change goes on after the slow session ended, and must not connect the stopped printer again.
        Assert.Single(otherConnector.Created);
    }

    [Fact]
    public async Task An_extension_change_nobody_waits_for_any_more_still_reaches_its_printers()
    {
        var token = TestContext.Current.CancellationToken;
        var slow = new SlowToStopSession();
        var other = new FakeSession();
        var registry = new ConnectorRegistry()
            .Add(new FakeConnector("acme.slow", _ => slow))
            .Add(new FakeConnector("acme.other", _ => other));
        var worker = new AgentWorker(new ExtensionManager(registry, new InMemoryStateStore()));
        var connectorChanges = 0;
        worker.ConnectorsChanged += () => Interlocked.Increment(ref connectorChanges);
        await worker.ApplyProfilesAsync([Printer("acme.slow"), Printer("acme.other")], token);
        await slow.Started.WaitAsync(TimeSpan.FromSeconds(30), token);
        var first = worker.SetExtensionEnabledAsync("acme.slow", false, token);
        await slow.ToldToStop.WaitAsync(TimeSpan.FromSeconds(30), token);
        using var waiting = new CancellationTokenSource();
        var second = worker.SetExtensionEnabledAsync("acme.other", false, waiting.Token);

        await waiting.CancelAsync();
        slow.Release();
        await first.WaitAsync(TimeSpan.FromSeconds(30), token);
        await second.WaitAsync(TimeSpan.FromSeconds(30), token);

        Assert.True(other.Disposed);
        Assert.Equal(2, connectorChanges);
        await worker.DisposeAsync();
    }

    [Fact]
    public async Task An_extension_change_cancelled_before_it_starts_changes_nothing()
    {
        var (worker, _, sessions, _) = Create(Printer());
        await worker.PushProfilesAsync(CancellationToken.None);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => worker.SetExtensionEnabledAsync("acme.fake", false, new CancellationToken(canceled: true)));

        Assert.False(Assert.Single(sessions).Disposed);
        Assert.Single(worker.ConnectorDescriptors);
        await worker.DisposeAsync();
    }

    [Fact]
    public async Task A_stopped_agent_starts_no_printers()
    {
        var (worker, connector, _, _) = Create(Printer());
        await worker.DisposeAsync();

        await worker.PushProfilesAsync(CancellationToken.None);

        Assert.Empty(connector.Created);
    }

    private sealed class SlowToStopSession : IPrinterSession
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _toldToStop = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Disposed => _closed.Task.IsCompleted;

        public Task Closed => _closed.Task;

        public Task Started => _started.Task;

        public Task ToldToStop => _toldToStop.Task;

        public void Release() => _released.TrySetResult();

        public async Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken)
        {
            await using var stopping = cancellationToken.Register(() => _toldToStop.TrySetResult());
            _started.TrySetResult();
            await _toldToStop.Task;
            await _released.Task;
        }

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ConnectionTestResult.Ok());

        public ValueTask DisposeAsync()
        {
            _closed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task A_disabled_extension_is_not_started_at_launch()
    {
        var (worker, connector, _, store) = Create(Printer());
        store.SaveDisabled(["acme.fake"]);
        var restarted = new TestWorker(
            new FakeTelemetry(),
            () => [Printer()],
            new ExtensionManager(new ConnectorRegistry().Add(connector), store));

        await restarted.PushProfilesAsync(CancellationToken.None);

        Assert.Empty(connector.Created);
        await restarted.DisposeAsync();
        await worker.DisposeAsync();
    }

    [Fact]
    public async Task Connection_test_for_a_disabled_connector_says_so()
    {
        var (worker, connector, _, _) = Create();
        await worker.SetExtensionEnabledAsync("acme.fake", false, CancellationToken.None);

        var result = await worker.TestConnectionAsync("acme.fake", Settings("10.0.0.1"), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("disabled", result.Error);
        Assert.Empty(connector.Created);
    }

    [Fact]
    public async Task A_change_that_cannot_be_saved_is_still_reported_and_reaches_its_printers()
    {
        var (worker, _, sessions, store) = Create(Printer());
        await worker.PushProfilesAsync(CancellationToken.None);
        var reported = worker.ConnectorDescriptors;
        worker.ConnectorsChanged += () => reported = worker.ConnectorDescriptors;
        store.SaveFails = true;

        await Assert.ThrowsAsync<IOException>(() => worker.SetExtensionEnabledAsync("acme.fake", false, CancellationToken.None));

        Assert.Empty(worker.ConnectorDescriptors);
        Assert.Empty(reported);
        Assert.True(Assert.Single(sessions).Disposed);
    }

    [Fact]
    public async Task Printers_that_cannot_be_applied_do_not_hide_why_a_change_failed()
    {
        var registry = new ConnectorRegistry().Add(new FakeConnector("acme.fake", _ => new FakeSession()));
        var store = new InMemoryStateStore();
        // The agent refuses a set that names a printer twice. Not a printer of the extension that is disabled below,
        // because those are left out of the set.
        var printer = Printer("acme.other");
        var worker = new TestWorker(new FakeTelemetry(), () => [printer, printer], new ExtensionManager(registry, store));
        await Assert.ThrowsAsync<ArgumentException>(() => worker.PushProfilesAsync(CancellationToken.None));

        Assert.False((await worker.ApproveExtensionAsync("acme.missing", CancellationToken.None)).Success);
        Assert.False((await worker.UninstallExtensionAsync("acme.missing", CancellationToken.None)).Success);
        await worker.SetExtensionEnabledAsync("acme.missing", false, CancellationToken.None);

        store.SaveFails = true;
        await Assert.ThrowsAsync<IOException>(() => worker.SetExtensionEnabledAsync("acme.fake", false, CancellationToken.None));
        await worker.DisposeAsync();
    }

    [Fact]
    public async Task Changed_connectors_are_reported_before_the_printers_restart()
    {
        IReadOnlyList<ConnectorDescriptor> reported = [];
        var reportedAtStart = new List<int>();
        var connector = new FakeConnector("acme.fake", _ =>
        {
            reportedAtStart.Add(reported.Count);
            return new FakeSession();
        });
        var worker = new TestWorker(
            new FakeTelemetry(), () => [Printer()], new ExtensionManager(new ConnectorRegistry().Add(connector), new InMemoryStateStore()));
        await worker.SetExtensionEnabledAsync("acme.fake", false, CancellationToken.None);
        await worker.PushProfilesAsync(CancellationToken.None);
        worker.ConnectorsChanged += () => reported = worker.ConnectorDescriptors;

        await worker.SetExtensionEnabledAsync("acme.fake", true, CancellationToken.None);

        Assert.Equal([1], reportedAtStart);
        await worker.DisposeAsync();
    }

    [Fact]
    public async Task Changing_an_unknown_extension_changes_nothing()
    {
        var (worker, _, _, store) = Create();

        await worker.SetExtensionEnabledAsync("acme.missing", false, CancellationToken.None);

        Assert.Empty(store.LoadDisabled());
    }

    [Fact]
    public async Task Connection_test_passes_every_entered_setting_to_the_connector()
    {
        var (worker, connector, _, _) = Create();
        var settings = new Dictionary<string, string>
        {
            ["url"] = "10.0.0.1",
            ["serialNumber"] = "01P",
            ["accessCode"] = "123456",
            ["empty"] = "",
        };

        await worker.TestConnectionAsync("acme.fake", settings, CancellationToken.None);

        var profile = Assert.Single(connector.Created);
        Assert.Equal("01P", profile.Get("serialNumber"));
        Assert.Equal("123456", profile.Get("accessCode"));
        Assert.Null(profile.Get("empty"));
    }

    [Fact]
    public async Task Reports_how_many_printers_use_each_extension()
    {
        var (worker, _, _, _) = Create(Printer(), Printer());
        await worker.PushProfilesAsync(CancellationToken.None);

        Assert.Equal(2, Assert.Single(worker.GetExtensions()).ActivePrinters);

        await worker.SetExtensionEnabledAsync("acme.fake", false, CancellationToken.None);

        Assert.Equal(0, Assert.Single(worker.GetExtensions()).ActivePrinters);
    }
}
