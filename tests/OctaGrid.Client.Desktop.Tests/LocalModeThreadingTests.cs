using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Agent.Hosting;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Events;
using OctaGrid.Application.Secrets;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Local;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Desktop.Tests;

/// <summary>
/// Local mode runs the backend and the agent in the app's process, and SQLite's async methods run synchronously, so
/// work that starts on the UI thread and is not moved off it freezes the window.
/// </summary>
public sealed class LocalModeThreadingTests : IDisposable
{
    private static readonly TimeSpan Patient = TimeSpan.FromMinutes(1);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "OctaGrid.Tests", Guid.NewGuid().ToString("N"));

    public LocalModeThreadingTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        // Pooled connections keep the file open.
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Enabling_a_printer_saves_it_and_starts_its_session_off_the_ui_thread()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var user = new ProbingCurrentUser(ui);
        var link = new ProbingLink(ui);
        await using var provider = NewLocalMode(user, link);
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        var workspace = Assert.Single(await provider.GetRequiredService<IWorkspacesClient>().GetWorkspaceListAsync(token));
        var printers = provider.GetRequiredService<IPrintersClient>();
        var request = new CreatePrinterRequest("Voron", "octagrid.moonraker", new Dictionary<string, string> { ["url"] = "http://127.0.0.1:1" }, new Dictionary<string, string>(), Enabled: false);
        var printer = await printers.CreatePrinterAsync(workspace.Id, request, token);
        var runtimes = new ClientRuntimeHost(provider.GetServices<IClientRuntime>());

        await ui.RunAsync(() =>
        {
            runtimes.Start();
            return Task.CompletedTask;
        });
        try
        {
            user.Watch();
            await ui.RunAsync(() => printers.SetPrinterEnabledAsync(printer.Id, true, token));

            Assert.False(user.CalledOnUi, "The save ran on the UI thread.");
            Assert.False(await link.PrinterSent(printer.Id).WaitAsync(Patient, token), "The agent got the printer on the UI thread.");
        }
        finally
        {
            await runtimes.StopAsync(Patient);
        }
    }

    [Fact]
    public async Task Hiding_an_action_saves_it_off_the_ui_thread()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var user = new ProbingCurrentUser(ui);
        await using var provider = NewLocalMode(user, new ProbingLink(ui));
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        var workspace = Assert.Single(await provider.GetRequiredService<IWorkspacesClient>().GetWorkspaceListAsync(token));
        var request = new CreatePrinterRequest("Voron", "octagrid.moonraker", new Dictionary<string, string> { ["url"] = "http://127.0.0.1:1" }, new Dictionary<string, string>(), Enabled: false);
        var printer = await provider.GetRequiredService<IPrintersClient>().CreatePrinterAsync(workspace.Id, request, token);
        var commands = provider.GetRequiredService<IPrinterCommandsClient>();

        user.Watch();
        await ui.RunAsync(() => commands.SetPrinterActionHiddenAsync(printer.Id, "macro:PURGE", true, token));

        Assert.False(user.CalledOnUi, "The save ran on the UI thread.");
        Assert.Equal(["macro:PURGE"], await commands.GetHiddenPrinterActionsAsync(printer.Id, token));
    }

    [Fact]
    public async Task Stopping_waits_for_a_switch_that_is_still_being_saved()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var user = new ProbingCurrentUser(ui);
        await using var provider = NewLocalMode(user, new ProbingLink(ui));
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        var workspace = Assert.Single(await provider.GetRequiredService<IWorkspacesClient>().GetWorkspaceListAsync(token));
        var printers = provider.GetRequiredService<IPrintersClient>();
        var request = new CreatePrinterRequest("Voron", "octagrid.moonraker", new Dictionary<string, string> { ["url"] = "http://127.0.0.1:1" }, new Dictionary<string, string>(), Enabled: false);
        var printer = await printers.CreatePrinterAsync(workspace.Id, request, token);
        var runtimes = new ClientRuntimeHost(provider.GetServices<IClientRuntime>());
        runtimes.Start();

        using var held = user.Hold();
        var saving = printers.SetPrinterEnabledAsync(printer.Id, true, token);
        var stopping = runtimes.StopAsync(Patient);

        // The delay only bounds how long a stop that does not wait gets to show it; it cannot fail a correct one.
        var first = await Task.WhenAny(stopping, Task.Delay(TimeSpan.FromMilliseconds(500), token));
        held.Set();
        await stopping;

        Assert.NotSame(stopping, first);
        Assert.True(saving.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task A_switch_made_while_the_agent_is_stopping_is_waited_for()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var link = new ProbingLink(ui);
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), link);
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        var calls = provider.GetRequiredService<LocalCalls>();
        var runtime = provider.GetServices<IClientRuntime>().OfType<LocalClientRuntime>().Single();
        using var stop = new CancellationTokenSource();
        var agentReply = link.HoldReplies();
        var running = runtime.StartAsync(stop.Token);
        await link.Asked.WaitAsync(Patient, token);

        // The runtime is stopping, but cannot finish before the agent has answered.
        await stop.CancelAsync();
        var stored = new TaskCompletionSource();
        var save = calls.SaveOffCallerThread<IServiceProvider>((_, _) => stored.Task, token);
        agentReply.SetResult();

        // The delay only bounds how long a stop that does not wait gets to show it; it cannot fail a correct one.
        await Task.WhenAny(running, Task.Delay(TimeSpan.FromMilliseconds(500), token));
        Assert.False(running.IsCompleted);
        stored.SetResult();
        await running.WaitAsync(Patient, token);
        Assert.True(save.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task An_agent_that_does_not_take_its_printers_in_time_at_startup_gets_them_later()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var link = new ProbingLink(ui) { TimesOut = true };
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), link);
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        var runtime = provider.GetServices<IClientRuntime>().OfType<LocalClientRuntime>().Single();
        var retries = provider.GetRequiredService<AgentProfileRetries>();
        using var stop = new CancellationTokenSource();

        var running = runtime.StartAsync(stop.Token);
        SpinWait.SpinUntil(() => running.IsCompleted || retries.PendingCount > 0, Patient);

        Assert.False(running.IsCompleted);
        Assert.Equal(1, retries.PendingCount);
        await stop.CancelAsync();
        await Record.ExceptionAsync(() => running.WaitAsync(Patient, token));
    }

    [Fact]
    public async Task Waiting_for_saves_includes_one_started_during_the_wait()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), new ProbingLink(ui));
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        var calls = provider.GetRequiredService<LocalCalls>();
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();

        var firstSave = calls.SaveOffCallerThread<IServiceProvider>((_, _) => first.Task, token);
        var waiting = calls.WhenSavedAsync();
        var secondSave = calls.SaveOffCallerThread<IServiceProvider>((_, _) => second.Task, token);
        first.SetResult();
        await firstSave;

        // Completes the second save only once the wait has had the chance to end without it.
        await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromMilliseconds(500), token));
        Assert.False(waiting.IsCompleted);
        second.SetResult();
        await waiting.WaitAsync(Patient, token);
        Assert.True(secondSave.IsCompletedSuccessfully);
    }

    private ServiceProvider NewLocalMode(ICurrentUserAccessor user, IAgentLink link)
    {
        var extensions = Path.Combine(_folder, "extensions");
        var state = Path.Combine(_folder, "state.json");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(user);
        services.AddSingleton<ISecretKeySource, FixedKey>();
        services.AddSingleton<IClientMessageHandler, IgnoringMessageHandler>();
        services.AddOctaGridClientLocal(() => new LocalModeDataPaths(Path.Combine(_folder, "octagrid.db"), extensions, state));
        // Again, with every folder in the temporary one: Local mode's own cache folder is the user's.
        services.AddOctaGridAgent(() => new AgentHostingOptions(
            extensions,
            state,
            Path.Combine(_folder, "uploads"),
            Path.Combine(_folder, "file-cache"),
            Path.Combine(_folder, "connectors"),
            Path.Combine(_folder, "downloads")));
        services.AddSingleton(link);
        return services.BuildServiceProvider();
    }

    /// <summary>One thread that runs what is posted to it, in order, like the UI thread.</summary>
    private sealed class SingleThreadContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _posted = [];
        private readonly Thread _thread;

        public SingleThreadContext()
        {
            _thread = new Thread(Run) { IsBackground = true };
            _thread.Start();
        }

        public bool IsCurrent => Thread.CurrentThread == _thread;

        public override void Post(SendOrPostCallback d, object? state) => _posted.Add((d, state));

        public Task RunAsync(Func<Task> action)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(async _ =>
            {
                try
                {
                    await action();
                    done.SetResult();
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
            }, null);
            return done.Task;
        }

        public void Dispose()
        {
            _posted.CompleteAdding();
            _thread.Join();
            _posted.Dispose();
        }

        private void Run()
        {
            SetSynchronizationContext(this);
            foreach (var (callback, state) in _posted.GetConsumingEnumerable())
            {
                callback(state);
            }
        }
    }

    /// <summary>Asked for the user at the start of every call to an application service, on the thread the call runs on.</summary>
    private sealed class ProbingCurrentUser : ICurrentUserAccessor
    {
        private readonly SingleThreadContext _ui;
        private Guid? _userId;
        private volatile bool _watching;
        private volatile bool _calledOnUi;
        private volatile ManualResetEventSlim? _held;

        public ProbingCurrentUser(SingleThreadContext ui) => _ui = ui;

        public bool CalledOnUi => _calledOnUi;

        public void Watch() => _watching = true;

        /// <summary>Makes every call from now on wait until the returned event is set.</summary>
        public ManualResetEventSlim Hold() => _held = new ManualResetEventSlim();

        public void Clear() => _userId = null;

        public Guid? GetCurrentUserId()
        {
            _calledOnUi |= _watching && _ui.IsCurrent;
            _held?.Wait(Patient);
            return _userId;
        }

        public void SetCurrentUserId(Guid userId) => _userId = userId;
    }

    /// <summary>An agent that only notes on which thread it is asked to run a printer.</summary>
    private sealed class ProbingLink : IAgentLink
    {
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<bool>> _sent = new();
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SingleThreadContext _ui;
        private Task _replies = Task.CompletedTask;

        public ProbingLink(SingleThreadContext ui) => _ui = ui;

        /// <summary>The agent gets what it is sent, but does not answer before the deadline.</summary>
        public bool TimesOut { get; init; }

        /// <summary>Completes once the agent has been sent anything.</summary>
        public Task Asked => _asked.Task;

        /// <summary>Makes the agent answer only once the returned source completes, whether or not the request is cancelled.</summary>
        public TaskCompletionSource HoldReplies()
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _replies = release.Task;
            return release;
        }

        /// <summary>Completes once the agent is sent the printer: true when that happened on the UI thread.</summary>
        public Task<bool> PrinterSent(Guid printerId) => Sent(printerId).Task;

        public AgentConnectionState GetConnectionState(Guid agentId) => AgentConnectionState.Online;

        public async Task<TReply> SendAsync<TReply>(Guid agentId, AgentRequest<TReply> request, CancellationToken cancellationToken)
            where TReply : AgentReply
        {
            var profiles = Assert.IsType<ApplyPrinterProfilesRequest>(request).Profiles;
            foreach (var profile in profiles)
            {
                Sent(profile.PrinterId).TrySetResult(_ui.IsCurrent);
            }

            _asked.TrySetResult();
            await _replies;
            if (TimesOut)
            {
                throw new AgentTimeoutException(agentId, "The agent did not answer in time.");
            }

            return (TReply)(AgentReply)new AgentAck();
        }

        public AgentNotificationSubscription Subscribe(AgentNotificationChannel channel) => new(channel);

        private TaskCompletionSource<bool> Sent(Guid printerId) =>
            _sent.GetOrAdd(printerId, _ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    private sealed class FixedKey : ISecretKeySource
    {
        public byte[] GetOrCreateKey() => new byte[AesGcmSecretProtector.KeySize];
    }

    private sealed class IgnoringMessageHandler : IClientMessageHandler
    {
        public void Handle(EntityChanged entity)
        {
        }

        public void Handle(PrinterTelemetry telemetryMessage, TelemetrySample? sample)
        {
        }

        public void Handle(PrinterEventRecorded recorded)
        {
        }

        public void Handle(PrinterConsoleLineRecorded recorded)
        {
        }

        public void Handle(PrinterActionsChanged changed)
        {
        }

        public void Handle(AgentConnectorsChanged changed)
        {
        }
    }
}
