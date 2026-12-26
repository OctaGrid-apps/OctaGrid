using OctaGrid.Application.Services;
using OctaGrid.Application.Telemetry;
using OctaGrid.Data;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Testing;

namespace OctaGrid.Application.Tests;

public sealed class PrinterWatchServiceTests : IDisposable
{
    private static readonly Guid Desktop = Guid.NewGuid();
    private static readonly Guid Browser = Guid.NewGuid();

    private readonly AgentLinkFixture _fixture = new();
    private readonly PrinterWatchRegistry _registry = new();
    private readonly ManualTimeProvider _time = new();

    public void Dispose() => _fixture.Dispose();

    private Task<IReadOnlyList<Protocol.Messaging.PrinterBackfill>> Watch(
        Guid watcherId, Guid[] printerIds, IReadOnlyDictionary<Guid, DateTimeOffset>? resume = null, Guid? userId = null, Guid[]? consoleIds = null) =>
        WatchUntil(CancellationToken.None, watcherId, printerIds, resume, userId, consoleIds);

    private async Task<IReadOnlyList<Protocol.Messaging.PrinterBackfill>> WatchUntil(
        CancellationToken cancelled, Guid watcherId, Guid[] printerIds, IReadOnlyDictionary<Guid, DateTimeOffset>? resume = null, Guid? userId = null, Guid[]? consoleIds = null)
    {
        await using var context = _fixture.NewContext();
        return await NewService(context).Watch(userId ?? _fixture.UserId, watcherId, printerIds, consoleIds ?? [], resume, cancelled);
    }

    private PrinterWatchService NewService(OctaGridContext context) => new(AgentLinkFixture.Routing(context), _fixture.Link, _registry, _time);

    // A call that waits for the wrong agent would never end; this makes it fail instead.
    private static Task<T> Ends<T>(Task<T> call) => call.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    private List<SetWatchedPrintersRequest> WatchRequests() =>
        _fixture.Link.Sent.Select(s => s.Request).OfType<SetWatchedPrintersRequest>().ToList();

    private List<GetPrinterBackfillRequest> BackfillRequests() =>
        _fixture.Link.Sent.Select(s => s.Request).OfType<GetPrinterBackfillRequest>().ToList();

    [Fact]
    public async Task Watching_tells_the_agent_first_and_returns_state_and_history_of_every_printer()
    {
        var first = await _fixture.CreatePrinter();
        var second = await _fixture.CreatePrinter();

        var backfills = await Watch(Desktop, [first.Id, second.Id]);

        Assert.Equal([first.Id, second.Id], backfills.Select(b => b.PrinterId));
        Assert.All(backfills, b => Assert.Equal(UniversalPrinterState.Idle, b.Current.State));
        Assert.All(_fixture.Link.Sent, s => Assert.Equal(_fixture.AgentId, s.AgentId));
        Assert.IsType<SetWatchedPrintersRequest>(_fixture.Link.Sent[0].Request);
        Assert.Equal(new[] { first.Id, second.Id }.Order(), Assert.Single(WatchRequests()).PrinterIds.Order());
        Assert.All(Assert.Single(BackfillRequests()).Printers, q => Assert.Null(q.After));
    }

    [Fact]
    public async Task Watching_the_same_printers_again_sends_nothing_and_returns_nothing()
    {
        var printer = await _fixture.CreatePrinter();
        await Watch(Desktop, [printer.Id]);
        _fixture.Link.Sent.Clear();

        var backfills = await Watch(Desktop, [printer.Id]);

        Assert.Empty(backfills);
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task Adding_a_printer_returns_only_the_new_one_and_sends_the_whole_set()
    {
        var first = await _fixture.CreatePrinter();
        var second = await _fixture.CreatePrinter();
        await Watch(Desktop, [first.Id]);
        _fixture.Link.Sent.Clear();

        var backfills = await Watch(Desktop, [first.Id, second.Id]);

        Assert.Equal([second.Id], backfills.Select(b => b.PrinterId));
        Assert.Equal(new[] { first.Id, second.Id }.Order(), Assert.Single(WatchRequests()).PrinterIds.Order());
    }

    [Fact]
    public async Task A_resumed_printer_is_returned_again_from_its_last_sample()
    {
        var printer = await _fixture.CreatePrinter();
        await Watch(Desktop, [printer.Id]);
        _fixture.Link.Sent.Clear();
        var last = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

        var backfills = await Watch(Desktop, [printer.Id], new Dictionary<Guid, DateTimeOffset> { [printer.Id] = last });

        Assert.Equal([printer.Id], backfills.Select(b => b.PrinterId));
        Assert.Equal(new PrinterBackfillQuery(printer.Id, last), Assert.Single(Assert.Single(BackfillRequests()).Printers));
        Assert.Empty(WatchRequests());
    }

    [Fact]
    public async Task An_agent_streams_a_printer_while_any_watcher_shows_it()
    {
        var printer = await _fixture.CreatePrinter();
        await Watch(Desktop, [printer.Id]);
        await Watch(Browser, [printer.Id]);

        await Watch(Desktop, []);
        Assert.Single(WatchRequests());

        await Watch(Browser, []);
        Assert.Empty(WatchRequests()[^1].PrinterIds);
    }

    [Fact]
    public async Task An_agent_sends_console_lines_while_any_watcher_has_the_console_open()
    {
        var printer = await _fixture.CreatePrinter();
        var other = await _fixture.CreatePrinter();
        await Watch(Desktop, [printer.Id, other.Id]);
        Assert.Empty(WatchRequests()[^1].ConsolePrinterIds);

        Assert.Empty(await Watch(Desktop, [printer.Id, other.Id], consoleIds: [printer.Id]));
        Assert.Equal([printer.Id], WatchRequests()[^1].ConsolePrinterIds);
        Assert.Equal(new[] { printer.Id, other.Id }.Order(), WatchRequests()[^1].PrinterIds.Order());

        await Watch(Browser, [printer.Id], consoleIds: [printer.Id]);
        await Watch(Desktop, []);
        Assert.Equal([printer.Id], WatchRequests()[^1].ConsolePrinterIds);

        await Watch(Browser, [printer.Id]);
        Assert.Empty(WatchRequests()[^1].ConsolePrinterIds);
        Assert.Equal([printer.Id], WatchRequests()[^1].PrinterIds);
    }

    [Fact]
    public async Task The_console_of_a_printer_the_user_may_not_view_or_does_not_show_is_not_sent()
    {
        var printer = await _fixture.CreatePrinter();
        var hidden = await _fixture.CreatePrinter();

        await Watch(Browser, [printer.Id], userId: Guid.NewGuid(), consoleIds: [printer.Id]);
        Assert.Empty(_fixture.Link.Sent);

        await Watch(Desktop, [printer.Id], consoleIds: [hidden.Id]);
        Assert.Empty(Assert.Single(WatchRequests()).ConsolePrinterIds);
    }

    [Fact]
    public async Task A_printer_without_an_agent_is_offline_and_no_agent_is_asked_about_it()
    {
        var printer = await _fixture.CreatePrinter();
        _fixture.UnassignPrinter(printer.Id);

        var backfill = Assert.Single(await Watch(Desktop, [printer.Id]));

        Assert.Equal(UniversalPrinterState.Offline, backfill.Current.State);
        Assert.Empty(backfill.History);
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task The_printers_of_an_unreachable_agent_are_offline_instead_of_failing_the_call()
    {
        var printer = await _fixture.CreatePrinter();
        _fixture.Link.Unreachable.Add(_fixture.AgentId);

        var backfill = Assert.Single(await Watch(Desktop, [printer.Id]));

        Assert.Equal(UniversalPrinterState.Offline, backfill.Current.State);
    }

    [Fact]
    public async Task A_printer_the_user_may_not_view_comes_back_offline_and_is_not_streamed()
    {
        var printer = await _fixture.CreatePrinter();

        var backfill = Assert.Single(await Watch(Desktop, [printer.Id], userId: Guid.NewGuid()));

        Assert.Equal(UniversalPrinterState.Offline, backfill.Current.State);
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task An_agent_that_refused_its_watch_list_is_sent_it_again_on_the_next_call()
    {
        var printer = await _fixture.CreatePrinter();
        _fixture.Link.Refused = typeof(SetWatchedPrintersRequest);
        await Assert.ThrowsAnyAsync<AppException>(() => Watch(Desktop, [printer.Id]));

        _fixture.Link.Refused = null;
        await Watch(Desktop, [printer.Id]);

        Assert.Equal([printer.Id], Assert.Single(WatchRequests()).PrinterIds);
    }

    [Fact]
    public async Task An_agent_that_was_not_connected_is_sent_its_watch_list_on_the_next_call()
    {
        var printer = await _fixture.CreatePrinter();
        _fixture.Link.Unreachable.Add(_fixture.AgentId);
        await Watch(Desktop, [printer.Id]);

        _fixture.Link.Unreachable.Clear();
        await Watch(Desktop, [printer.Id]);

        Assert.Equal([printer.Id], Assert.Single(WatchRequests()).PrinterIds);
    }

    [Fact]
    public async Task An_agent_that_does_not_answer_does_not_hold_up_a_client_that_shows_other_printers()
    {
        var silentAgent = _fixture.AddAgent();
        var silent = await _fixture.CreatePrinter(agentId: silentAgent);
        var other = await _fixture.CreatePrinter(agentId: _fixture.AgentId);
        var answers = new TaskCompletionSource();
        _fixture.Link.AnswersAfter[silentAgent] = answers.Task;
        var waiting = Watch(Desktop, [silent.Id]);

        var backfill = Assert.Single(await Ends(Watch(Browser, [other.Id])));

        Assert.Equal(UniversalPrinterState.Idle, backfill.Current.State);
        Assert.False(waiting.IsCompleted);
        answers.SetResult();
        await Ends(waiting);
    }

    [Fact]
    public async Task A_client_that_no_longer_shows_the_printers_of_a_silent_agent_does_not_wait_for_it()
    {
        var silentAgent = _fixture.AddAgent();
        var silent = await _fixture.CreatePrinter(agentId: silentAgent);
        var other = await _fixture.CreatePrinter(agentId: _fixture.AgentId);
        await Watch(Desktop, [silent.Id]);
        _fixture.Link.AnswersAfter[silentAgent] = new TaskCompletionSource().Task;

        var backfill = Assert.Single(await Ends(Watch(Desktop, [other.Id])));

        Assert.Equal(UniversalPrinterState.Idle, backfill.Current.State);
        var (_, last) = _fixture.Link.Sent.Last(s => s.AgentId == silentAgent);
        Assert.Empty(Assert.IsType<SetWatchedPrintersRequest>(last).PrinterIds);
    }

    [Fact]
    public async Task A_send_nobody_waits_for_is_given_up_so_a_later_client_can_reach_the_agent()
    {
        var printer = await _fixture.CreatePrinter();
        await Watch(Desktop, [printer.Id]);
        _fixture.Link.AnswersAfter[_fixture.AgentId] = new TaskCompletionSource().Task;
        await Ends(Watch(Desktop, []));
        _fixture.Link.AnswersAfter.Clear();
        var browser = Watch(Browser, [printer.Id]);
        Assert.False(browser.IsCompleted);

        _time.Advance(PrinterWatchService.BackgroundSendTimeout);

        Assert.Equal(UniversalPrinterState.Idle, Assert.Single(await Ends(browser)).Current.State);
        Assert.Equal([printer.Id], WatchRequests()[^1].PrinterIds);
    }

    [Fact]
    public async Task One_call_asks_its_agents_at_the_same_time()
    {
        var secondAgent = _fixture.AddAgent();
        _fixture.Connectors.Report(secondAgent, []);
        var first = await _fixture.CreatePrinter(agentId: _fixture.AgentId);
        var second = await _fixture.CreatePrinter(agentId: secondAgent);
        var answers = new TaskCompletionSource();
        _fixture.Link.AnswersAfter[_fixture.AgentId] = answers.Task;
        _fixture.Link.AnswersAfter[secondAgent] = answers.Task;

        var call = Watch(Desktop, [first.Id, second.Id]);

        Assert.Equal(new[] { _fixture.AgentId, secondAgent }.Order(), _fixture.Link.Sent.Select(s => s.AgentId).Order());
        answers.SetResult();
        Assert.Equal([first.Id, second.Id], (await Ends(call)).Select(b => b.PrinterId));
    }

    [Fact]
    public async Task Changes_made_while_an_agent_is_busy_reach_it_as_one_set_with_all_of_them()
    {
        var first = await _fixture.CreatePrinter();
        var second = await _fixture.CreatePrinter();
        var third = await _fixture.CreatePrinter();
        var answers = new TaskCompletionSource();
        _fixture.Link.AnswersAfter[_fixture.AgentId] = answers.Task;
        var calls = new[] { Watch(Desktop, [first.Id]), Watch(Browser, [second.Id]), Watch(Guid.NewGuid(), [third.Id]) };

        answers.SetResult();
        await Ends(Task.WhenAll(calls));

        var sets = WatchRequests();
        Assert.Equal(2, sets.Count);
        Assert.Equal([first.Id], sets[0].PrinterIds);
        Assert.Equal(new[] { first.Id, second.Id, third.Id }.Order(), sets[1].PrinterIds.Order());
    }

    [Fact]
    public async Task History_is_read_only_once_the_agent_streams_the_printer_also_when_another_client_made_it_stream()
    {
        var printer = await _fixture.CreatePrinter();
        var answers = new TaskCompletionSource();
        _fixture.Link.AnswersAfter[_fixture.AgentId] = answers.Task;

        var desktop = Watch(Desktop, [printer.Id]);
        var browser = Watch(Browser, [printer.Id]);

        Assert.Empty(BackfillRequests());
        answers.SetResult();
        await Ends(Task.WhenAll(desktop, browser));
        Assert.Single(WatchRequests());
        Assert.Equal(2, BackfillRequests().Count);
    }

    [Fact]
    public async Task A_client_that_waits_for_a_set_whose_send_was_cancelled_sends_it_itself()
    {
        var printer = await _fixture.CreatePrinter();
        _fixture.Link.AnswersAfter[_fixture.AgentId] = new TaskCompletionSource().Task;
        using var gone = new CancellationTokenSource();
        var desktop = WatchUntil(gone.Token, Desktop, [printer.Id]);
        var browser = Watch(Browser, [printer.Id]);
        _fixture.Link.AnswersAfter.Clear();

        await gone.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Ends(desktop));
        Assert.Equal(UniversalPrinterState.Idle, Assert.Single(await Ends(browser)).Current.State);
        Assert.Equal(2, WatchRequests().Count);
    }

    [Fact]
    public async Task A_set_nobody_waits_for_that_an_agent_did_not_take_is_sent_again_by_the_next_call_of_any_client()
    {
        var failingAgent = _fixture.AddAgent();
        var failing = await _fixture.CreatePrinter(agentId: failingAgent);
        var other = await _fixture.CreatePrinter(agentId: _fixture.AgentId);
        await Watch(Desktop, [failing.Id]);
        _fixture.Link.Refused = typeof(SetWatchedPrintersRequest);
        await Watch(Desktop, []);
        _fixture.Link.Refused = null;
        _fixture.Link.Sent.Clear();

        await Watch(Browser, [other.Id]);

        var (_, request) = Assert.Single(_fixture.Link.Sent, s => s.AgentId == failingAgent);
        Assert.Empty(Assert.IsType<SetWatchedPrintersRequest>(request).PrinterIds);
    }
}
