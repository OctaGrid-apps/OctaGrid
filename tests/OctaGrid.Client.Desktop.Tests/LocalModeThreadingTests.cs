using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Agent.Hosting;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Events;
using OctaGrid.Application.Library;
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
using OctaGrid.Protocol.PrintHistory;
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
        Assert.Equal(["macro:PURGE"], (await commands.GetPrinterActionPreferencesAsync(printer.Id, token)).Hidden);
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

    [Fact]
    public async Task Reading_and_saving_run_off_the_ui_thread()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var user = new ProbingCurrentUser(ui);
        await using var provider = NewLocalMode(user, new ProbingLink(ui));
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        var workspaces = provider.GetRequiredService<IWorkspacesClient>();
        var history = provider.GetRequiredService<IPrintHistoryClient>();
        var workspace = Assert.Single(await workspaces.GetWorkspaceListAsync(token));
        var onUi = new List<string>();

        foreach (var (name, call) in new (string, Func<Task>)[]
        {
            ("current user", () => provider.GetRequiredService<IUsersClient>().GetCurrentUserAsync(token)),
            ("workspaces", () => workspaces.GetWorkspaceListAsync(token)),
            ("rename", () => workspaces.UpdateWorkspaceAsync(workspace.Id, "Workshop", token)),
            ("printers", () => provider.GetRequiredService<IPrintersClient>().GetPrintersListAsync(workspace.Id, new GetPrintersQuery(Enabled: null), token)),
            ("library", () => provider.GetRequiredService<ILibraryClient>().GetLibraryAsync(workspace.Id, token)),
            ("history", () => history.GetHistoryAsync(workspace.Id, new GetPrintHistoryQuery(), token)),
            ("clear history", () => history.ClearHistoryAsync(workspace.Id, token)),
        })
        {
            user.Watch();
            await ui.RunAsync(call);
            if (user.CalledOnUi)
            {
                onUi.Add(name);
            }
        }

        Assert.Empty(onUi);
    }

    [Fact]
    public async Task Calls_run_one_at_a_time_in_the_order_they_were_made()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), new ProbingLink(ui));
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        var calls = provider.GetRequiredService<LocalCalls>();
        var order = new ConcurrentQueue<int>();
        var running = 0;
        var overlapped = false;
        Task[] made = [];

        await ui.RunAsync(() =>
        {
            made = Enumerable.Range(0, 50).Select(i => calls.Run<IServiceProvider>((_, _) =>
            {
                overlapped |= Interlocked.Increment(ref running) > 1;
                order.Enqueue(i);
                Thread.Yield();
                Interlocked.Decrement(ref running);
                return Task.CompletedTask;
            }, token)).ToArray();
            return Task.CompletedTask;
        });
        await Task.WhenAll(made).WaitAsync(Patient, token);

        Assert.Equal(Enumerable.Range(0, 50), order);
        Assert.False(overlapped);
    }

    [Fact]
    public async Task A_call_that_waits_for_the_agent_holds_up_no_other_and_goes_on_off_the_ui_thread()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), new ProbingLink(ui));
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        var calls = provider.GetRequiredService<LocalCalls>();
        var answer = new TaskCompletionSource();
        var wentOnOnUi = false;
        Task waiting = Task.CompletedTask;

        await ui.RunAsync(() =>
        {
            waiting = calls.Run<IServiceProvider>(async (_, _) =>
            {
                await answer.Task;
                wentOnOnUi = ui.IsCurrent;
            }, token);
            return calls.Run<IServiceProvider>((_, _) => Task.CompletedTask, token);
        }).WaitAsync(Patient, token);

        Assert.False(waiting.IsCompleted);
        answer.SetResult();
        await waiting.WaitAsync(Patient, token);
        Assert.False(wentOnOnUi);
    }

    [Fact]
    public async Task Clearing_the_history_and_adding_a_file_run_next_to_other_calls()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), new ProbingLink(ui));
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        var workspace = Assert.Single(await provider.GetRequiredService<IWorkspacesClient>().GetWorkspaceListAsync(token));
        var library = provider.GetRequiredService<ILibraryClient>();
        var folderId = (await library.GetLibraryAsync(workspace.Id, token)).RootFolderId;
        var calls = provider.GetRequiredService<LocalCalls>();
        using var held = new ManualResetEventSlim();
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = Task.Run(() => calls.Run<IServiceProvider>((_, _) =>
        {
            running.SetResult();
            held.Wait(Patient, token);
            return Task.CompletedTask;
        }, token), token);
        await running.Task.WaitAsync(Patient, token);

        try
        {
            await provider.GetRequiredService<IPrintHistoryClient>().ClearHistoryAsync(workspace.Id, token).WaitAsync(TimeSpan.FromSeconds(20), token);
            await library.AddFileAsync(folderId, new MemoryStream("G28"u8.ToArray()), "part.gcode", token).WaitAsync(TimeSpan.FromSeconds(20), token);
            Assert.False(holding.IsCompleted);
        }
        finally
        {
            held.Set();
        }

        await holding;
    }

    [Fact]
    public async Task Stopping_waits_for_a_change_that_is_being_saved_but_not_for_an_agent_that_does_not_answer()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var user = new ProbingCurrentUser(ui);
        await using var provider = NewLocalMode(user, new ProbingLink(ui));
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        var workspaces = provider.GetRequiredService<IWorkspacesClient>();
        var workspace = Assert.Single(await workspaces.GetWorkspaceListAsync(token));
        var calls = provider.GetRequiredService<LocalCalls>();
        var answer = new TaskCompletionSource();
        var unanswered = calls.Run<IServiceProvider>((_, _) => answer.Task, token);
        await calls.WhenSavedAsync().WaitAsync(Patient, token);

        using var held = user.Hold();
        var saving = Task.Run(() => workspaces.UpdateWorkspaceAsync(workspace.Id, "Workshop", token), token);
        await user.Held.WaitAsync(Patient, token);
        var stopping = calls.WhenSavedAsync();

        // The delay only bounds how long a stop that does not wait gets to show it; it cannot fail a correct one.
        await Task.WhenAny(stopping, Task.Delay(TimeSpan.FromMilliseconds(500), token));
        Assert.False(stopping.IsCompleted);
        held.Set();
        await stopping.WaitAsync(Patient, token);

        Assert.False(unanswered.IsCompleted);
        answer.SetResult();
        await unanswered;
        Assert.Equal("Workshop", (await saving).Name);
    }

    [Fact]
    public async Task Printer_commands_keep_their_order_and_wait_for_no_other_call()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var link = new ProbingLink(ui);
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), link);
        var printerId = await NewPrinterAsync(provider, token);
        var calls = provider.GetRequiredService<LocalCalls>();
        var commands = provider.GetRequiredService<IPrinterCommandsClient>();
        using var held = new ManualResetEventSlim();
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = Task.Run(() => calls.Run<IServiceProvider>((_, _) =>
        {
            running.SetResult();
            held.Wait(Patient, token);
            return Task.CompletedTask;
        }, token), token);
        await running.Task.WaitAsync(Patient, token);

        try
        {
            await ui.RunAsync(() => Task.WhenAll(
            [
                .. Enumerable.Range(0, 20).Select(i => commands.SendConsoleCommandAsync(printerId, $"M117 {i}", token)),
                commands.PausePrintJobAsync(printerId, token),
                commands.ResumePrintJobAsync(printerId, token),
                commands.StopPrintJobAsync(printerId, token),
            ])).WaitAsync(TimeSpan.FromSeconds(20), token);
            Assert.False(holding.IsCompleted);
        }
        finally
        {
            held.Set();
        }

        await holding;
        Assert.Equal(Enumerable.Range(0, 20).Select(i => $"M117 {i}"), link.Commands.OfType<SendConsoleCommandRequest>().Select(r => r.Command));
        Assert.IsType<StopPrintRequest>(link.Commands.Last());
        Assert.False(link.CommandedOnUi, "A command was sent from the UI thread.");
    }

    [Fact]
    public async Task A_printer_command_is_sent_even_if_its_page_closes_before_its_turn()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var user = new ProbingCurrentUser(ui);
        var link = new ProbingLink(ui);
        await using var provider = NewLocalMode(user, link);
        var printerId = await NewPrinterAsync(provider, token);
        var commands = provider.GetRequiredService<IPrinterCommandsClient>();
        using var page = new CancellationTokenSource();

        using var held = user.Hold();
        var first = commands.SendConsoleCommandAsync(printerId, "G28", token);
        await user.Held.WaitAsync(Patient, token);
        var second = commands.SendConsoleCommandAsync(printerId, "M112", page.Token);
        await page.CancelAsync();
        held.Set();
        await first;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(Patient, token));
        // Commands run in order, so once this one is sent the one before it was, or never will be.
        await commands.SendConsoleCommandAsync(printerId, "G29", token).WaitAsync(Patient, token);

        Assert.Equal(["G28", "M112", "G29"], link.Commands.OfType<SendConsoleCommandRequest>().Select(r => r.Command));
    }

    [Fact]
    public async Task A_command_that_blocks_for_one_printer_does_not_hold_up_another_printers_stop()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var link = new ProbingLink(ui);
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), link);
        var stuckId = await NewPrinterAsync(provider, token);
        var otherId = await NewPrinterAsync(provider, token, "Other");
        var commands = provider.GetRequiredService<IPrinterCommandsClient>();
        using var release = new ManualResetEventSlim();
        link.OnCommand = request =>
        {
            if (request is SendConsoleCommandRequest)
            {
                release.Wait(Patient, token);
            }
        };

        var stuck = commands.SendConsoleCommandAsync(stuckId, "G28", token);
        try
        {
            await link.Asked.WaitAsync(Patient, token);
            await commands.StopPrintJobAsync(otherId, token).WaitAsync(TimeSpan.FromSeconds(20), token);
            Assert.False(stuck.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        await stuck;
    }

    [Fact]
    public async Task Actions_hidden_at_the_same_time_are_all_saved()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), new ProbingLink(ui));
        var printerId = await NewPrinterAsync(provider, token);
        var commands = provider.GetRequiredService<IPrinterCommandsClient>();
        var ids = Enumerable.Range(0, 20).Select(i => $"action{i}").ToList();

        await Task.WhenAll(ids.Select(id => commands.SetPrinterActionHiddenAsync(printerId, id, hidden: true, token)));

        Assert.Equal(ids.Order(), (await commands.GetPrinterActionPreferencesAsync(printerId, token)).Hidden.Order());
    }

    [Fact]
    public async Task Stopping_waits_for_what_a_call_does_once_the_agent_has_answered()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var link = new ProbingLink(ui);
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), link);
        var printerId = await NewPrinterAsync(provider, token);
        var calls = provider.GetRequiredService<LocalCalls>();
        var answer = link.HoldReplies(handOverAtOnce: true);
        var deleting = provider.GetRequiredService<IPrinterCommandsClient>().DeleteFileAsync(printerId, "a.gcode", token);
        await link.Asked.WaitAsync(Patient, token);

        // Another call holds the queue while the answer comes, so the rest of the delete is waiting for its turn.
        using var release = new ManualResetEventSlim();
        using var releaseRest = new ManualResetEventSlim();
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = calls.Run<IServiceProvider>((_, _) =>
        {
            running.SetResult();
            release.Wait(Patient, token);
            return Task.CompletedTask;
        }, token);
        await running.Task.WaitAsync(Patient, token);
        link.OnAnswered = () => releaseRest.Wait(Patient, token);
        answer.SetResult();
        var stopping = calls.WhenSavedAsync();
        release.Set();
        await holding;
        // The delay only bounds how long a stop that does not wait gets to show it; it cannot fail a correct one.
        await Task.WhenAny(stopping, Task.Delay(TimeSpan.FromMilliseconds(500), token));
        var stoppedEarly = stopping.IsCompleted;
        releaseRest.Set();

        Assert.False(stoppedEarly);
        await stopping.WaitAsync(Patient, token);
        await deleting.WaitAsync(Patient, token);
    }

    [Fact]
    public async Task Stopping_waits_for_a_call_whose_answer_comes_while_it_waits_for_a_save()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var link = new ProbingLink(ui);
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), link);
        var printerId = await NewPrinterAsync(provider, token);
        var calls = provider.GetRequiredService<LocalCalls>();
        var answer = link.HoldReplies(handOverAtOnce: true);
        var deleting = provider.GetRequiredService<IPrinterCommandsClient>().DeleteFileAsync(printerId, "a.gcode", token);
        await calls.Run<IServiceProvider>((_, _) => Task.CompletedTask, token);
        using var releaseRest = new ManualResetEventSlim();
        link.OnAnswered = () => releaseRest.Wait(Patient, token);
        var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saving = calls.SaveOffCallerThread<IServiceProvider>((_, _) => save.Task, token);

        var stopping = calls.WhenSavedAsync();
        // The queue is empty, so once this call is through, a stop that looked at the queue only at its start is past it.
        await calls.Run<IServiceProvider>((_, _) => Task.CompletedTask, token);
        answer.SetResult();
        save.SetResult();
        await saving;
        // The delay only bounds how long a stop that does not wait gets to show it; it cannot fail a correct one.
        await Task.WhenAny(stopping, Task.Delay(TimeSpan.FromMilliseconds(500), token));
        var stoppedEarly = stopping.IsCompleted;
        releaseRest.Set();

        Assert.False(stoppedEarly);
        await stopping.WaitAsync(Patient, token);
        await deleting.WaitAsync(Patient, token);
    }

    [Fact]
    public async Task Stopping_waits_for_a_call_whose_answer_comes_while_another_answered_call_holds_the_queue()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var link = new ProbingLink(ui);
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), link);
        var printerId = await NewPrinterAsync(provider, token);
        var calls = provider.GetRequiredService<LocalCalls>();
        var commands = provider.GetRequiredService<IPrinterCommandsClient>();
        var firstAnswer = link.HoldReplies(handOverAtOnce: true);
        var first = commands.DeleteFileAsync(printerId, "a.gcode", token);
        await calls.Run<IServiceProvider>((_, _) => Task.CompletedTask, token);
        var secondAnswer = link.HoldReplies(handOverAtOnce: true);
        var second = commands.DeleteFileAsync(printerId, "b.gcode", token);
        await calls.Run<IServiceProvider>((_, _) => Task.CompletedTask, token);
        using var releaseFirst = new ManualResetEventSlim();
        using var releaseSecond = new ManualResetEventSlim();
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        link.OnAnswered = () =>
        {
            if (holding.TrySetResult())
            {
                releaseFirst.Wait(Patient, token);
            }
            else
            {
                releaseSecond.Wait(Patient, token);
            }
        };

        firstAnswer.SetResult();
        await holding.Task.WaitAsync(Patient, token);
        var stopping = calls.WhenSavedAsync();
        secondAnswer.SetResult();
        releaseFirst.Set();
        // The delay only bounds how long a stop that does not wait gets to show it; it cannot fail a correct one.
        await Task.WhenAny(stopping, Task.Delay(TimeSpan.FromMilliseconds(500), token));
        var stoppedEarly = stopping.IsCompleted;
        releaseSecond.Set();

        Assert.False(stoppedEarly);
        await stopping.WaitAsync(Patient, token);
        await Task.WhenAll(first, second).WaitAsync(Patient, token);
    }

    [Fact]
    public async Task A_connector_that_blocks_on_work_it_started_does_not_stop_the_printers_commands()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var link = new ProbingLink(ui) { OnCommand = _ => BlockOnOwnWork() };
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), link);
        var printerId = await NewPrinterAsync(provider, token);
        var commands = provider.GetRequiredService<IPrinterCommandsClient>();

        await commands.SendConsoleCommandAsync(printerId, "G28", token).WaitAsync(Patient, token);
        await commands.StopPrintJobAsync(printerId, token).WaitAsync(Patient, token);

        Assert.Equal(2, link.Commands.Count);

        // The current scheduler is also what StartNew uses by default: the work joins the queue that this wait holds.
        static void BlockOnOwnWork() =>
            Task.Factory.StartNew(() => { }, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Current).Wait();
    }

    [Fact]
    public async Task Cancelling_a_printer_command_ends_the_wait_for_its_answer()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var link = new ProbingLink(ui);
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), link);
        var printerId = await NewPrinterAsync(provider, token);
        using var page = new CancellationTokenSource();
        var answer = link.HoldReplies();

        var command = provider.GetRequiredService<IPrinterCommandsClient>().SendConsoleCommandAsync(printerId, "G28", page.Token);
        await link.Asked.WaitAsync(Patient, token);
        await page.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.WaitAsync(Patient, token));
        answer.SetResult();
    }

    [Fact]
    public async Task Stopping_waits_for_an_import_that_first_asks_the_agent()
    {
        var token = TestContext.Current.CancellationToken;
        using var ui = new SingleThreadContext();
        var link = new ProbingLink(ui);
        await using var provider = NewLocalMode(new ProbingCurrentUser(ui), link);
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        var workspace = Assert.Single(await provider.GetRequiredService<IWorkspacesClient>().GetWorkspaceListAsync(token));
        var printers = provider.GetRequiredService<IPrintersClient>();
        var entry = new PrinterProfileEntry("Voron", ProbingLink.Connector.Id, new Dictionary<string, string>(), null, false, null);
        var answer = link.HoldReplies();

        var importing = printers.ImportPrinterProfilesAsync(workspace.Id, new ImportPrinterProfilesRequest([entry]), token);
        await link.Asked.WaitAsync(Patient, token);
        var stopping = provider.GetRequiredService<LocalCalls>().WhenSavedAsync();

        // The delay only bounds how long a stop that does not wait gets to show it; it cannot fail a correct one.
        await Task.WhenAny(stopping, Task.Delay(TimeSpan.FromMilliseconds(500), token));
        Assert.False(stopping.IsCompleted);
        answer.SetResult();
        await stopping.WaitAsync(Patient, token);
        Assert.Equal("Voron", Assert.Single(await importing).Name);
    }

    private static async Task<Guid> NewPrinterAsync(IServiceProvider provider, CancellationToken token, string name = "Voron")
    {
        await provider.GetRequiredService<IClientStartup>().PrepareAsync(token);
        var workspace = Assert.Single(await provider.GetRequiredService<IWorkspacesClient>().GetWorkspaceListAsync(token));

        // As the agent reports when it connects, so it is not asked for them here and the test sees only its own requests.
        var agent = Assert.Single(await provider.GetRequiredService<IAgentsClient>().GetAgentListAsync(workspace.Id, token));
        provider.GetRequiredService<AgentConnectors>().Report(agent.Id, [ProbingLink.Connector]);
        var request = new CreatePrinterRequest(name, "octagrid.moonraker", new Dictionary<string, string> { ["url"] = "http://127.0.0.1:1" }, new Dictionary<string, string>(), Enabled: false);
        return (await provider.GetRequiredService<IPrintersClient>().CreatePrinterAsync(workspace.Id, request, token)).Id;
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
        services.AddSingleton<ILibraryFileStore>(new FolderLibraryFileStore(Path.Combine(_folder, "library")));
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

        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                _posted.Add((d, state));
            }
            catch (InvalidOperationException)
            {
                // The test is over, as after a timeout; throwing here would end the test process instead of failing the test.
            }
        }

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

    /// <summary>Asked for or told the user in every call to an application service, on the thread the call runs on.</summary>
    private sealed class ProbingCurrentUser : ICurrentUserAccessor
    {
        private readonly TaskCompletionSource _heldCall = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SingleThreadContext _ui;
        private Guid? _userId;
        private volatile bool _watching;
        private volatile bool _calledOnUi;
        private volatile ManualResetEventSlim? _held;

        public ProbingCurrentUser(SingleThreadContext ui) => _ui = ui;

        public bool CalledOnUi => _calledOnUi;

        /// <summary>Completes once a call waits because of <see cref="Hold"/>.</summary>
        public Task Held => _heldCall.Task;

        /// <summary>Notes from now on, afresh, whether a call runs on the UI thread.</summary>
        public void Watch()
        {
            _calledOnUi = false;
            _watching = true;
        }

        /// <summary>Makes every call from now on wait until the returned event is set.</summary>
        public ManualResetEventSlim Hold() => _held = new ManualResetEventSlim();

        public void Clear() => _userId = null;

        public Guid? GetCurrentUserId()
        {
            _calledOnUi |= _watching && _ui.IsCurrent;
            if (_held is { } held)
            {
                _heldCall.TrySetResult();
                held.Wait(Patient);
            }

            return _userId;
        }

        public void SetCurrentUserId(Guid userId)
        {
            _calledOnUi |= _watching && _ui.IsCurrent;
            _userId = userId;
        }
    }

    /// <summary>An agent that only notes what it is asked, and on which thread it is asked to run a printer.</summary>
    private sealed class ProbingLink : IAgentLink
    {
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<bool>> _sent = new();
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SingleThreadContext _ui;
        private Task _replies = Task.CompletedTask;

        public ProbingLink(SingleThreadContext ui) => _ui = ui;

        public static ConnectorDescriptor Connector { get; } = new("test.connector", "Test", "1.0.0", "Test", ConnectorCapabilities.None, []);

        /// <summary>Every request that is not about which printers to run, in the order they came.</summary>
        public ConcurrentQueue<AgentRequest> Commands { get; } = new();

        public bool CommandedOnUi { get; private set; }

        /// <summary>Runs on the caller's thread for every such request, as a connector that blocks would.</summary>
        public Action<AgentRequest>? OnCommand { get; set; }

        /// <summary>Runs where the call goes on once the agent has answered.</summary>
        public Action? OnAnswered { get; set; }

        /// <summary>The agent gets what it is sent, but does not answer before the deadline.</summary>
        public bool TimesOut { get; init; }

        /// <summary>Completes once the agent has been sent anything.</summary>
        public Task Asked => _asked.Task;

        /// <summary>
        /// Makes the agent answer only once the returned source completes, whether or not the request is cancelled. Handed
        /// over at once, the call that waits is back in its queue when completing the source returns.
        /// </summary>
        public TaskCompletionSource HoldReplies(bool handOverAtOnce = false)
        {
            var release = new TaskCompletionSource(handOverAtOnce ? TaskCreationOptions.None : TaskCreationOptions.RunContinuationsAsynchronously);
            _replies = release.Task;
            return release;
        }

        /// <summary>Completes once the agent is sent the printer: true when that happened on the UI thread.</summary>
        public Task<bool> PrinterSent(Guid printerId) => Sent(printerId).Task;

        public AgentConnectionState GetConnectionState(Guid agentId) => AgentConnectionState.Online;

        public async Task<TReply> SendAsync<TReply>(Guid agentId, AgentRequest<TReply> request, CancellationToken cancellationToken)
            where TReply : AgentReply
        {
            if (request is ApplyPrinterProfilesRequest apply)
            {
                foreach (var profile in apply.Profiles)
                {
                    Sent(profile.PrinterId).TrySetResult(_ui.IsCurrent);
                }
            }
            else
            {
                Commands.Enqueue(request);
                CommandedOnUi |= _ui.IsCurrent;
            }

            _asked.TrySetResult();
            if (request is not ApplyPrinterProfilesRequest)
            {
                OnCommand?.Invoke(request);
            }

            await _replies.WaitAsync(request is SendConsoleCommandRequest ? cancellationToken : CancellationToken.None);
            OnAnswered?.Invoke();
            if (TimesOut)
            {
                throw new AgentTimeoutException(agentId, "The agent did not answer in time.");
            }

            AgentReply reply = request is GetConnectorsRequest ? new ConnectorsReply([Connector]) : new AgentAck();
            return (TReply)reply;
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
