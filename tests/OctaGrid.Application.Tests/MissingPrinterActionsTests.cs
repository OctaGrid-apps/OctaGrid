using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Authorization;
using OctaGrid.Application.Events;
using OctaGrid.Application.Services;
using OctaGrid.Application.Telemetry;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Notifications;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;
using OctaGrid.Testing;

namespace OctaGrid.Application.Tests;

/// <summary>
/// What users changed about an action the printer no longer offers (a renamed or removed macro) is forgotten once the
/// printer has been online on 30 days without it, as its agent reports the actions it offers, or when a user
/// clears it before that.
/// </summary>
public sealed class MissingPrinterActionsTests : IAsyncDisposable
{
    private readonly AgentLinkFixture _fixture = new();
    private readonly ServiceProvider _services;
    private readonly ManualTimeProvider _time = new();

    public MissingPrinterActionsTests()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => _fixture.NewContext());
        services.AddScoped<PrinterStateService>();
        services.AddSingleton<IAgentLink>(_fixture.Link);
        services.AddSingleton(_fixture.Connectors);
        services.AddSingleton<IMessagePublisher>(new NoClients());
        services.AddSingleton<PrinterStateRecorder>();
        services.AddSingleton(sp => new MissingPrinterActionsExpiry(sp.GetRequiredService<IServiceScopeFactory>(), _fixture.Link, _time));
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        _fixture.Dispose();
    }

    private PrinterStateRecorder Recorder => _services.GetRequiredService<PrinterStateRecorder>();

    private MissingPrinterActionsExpiry Expiry => _services.GetRequiredService<MissingPrinterActionsExpiry>();

    /// <summary>A printer whose users changed two macros and hid, pinned and unpinned others, reported online.</summary>
    private async Task<Guid> PrinterWithChangedActions()
    {
        var printerId = (await _fixture.CreatePrinter()).Id;
        await using (var context = _fixture.NewContext())
        {
            var printer = await context.Printers.SingleAsync(p => p.Id == printerId);
            printer.CustomizeAction(new PrinterActionCustomization("macro:OLD", "Old", null, null, null, null, [UniversalPrinterState.Idle]));
            printer.CustomizeAction(new PrinterActionCustomization("macro:KEPT", "Kept", null, null, null, null, [UniversalPrinterState.Idle]));
            printer.SetActionHidden("macro:GONE", true);
            printer.PinActions(["macro:KEPT", "macro:GONE"], ["macro:OLD"]);
            await context.SaveChangesAsync();
        }

        await Report(new PrinterStateChanged(printerId, null, UniversalPrinterState.Idle, null, _time.GetUtcNow()));
        return printerId;
    }

    private async Task Report(Protocol.AgentLink.AgentNotification notification, Guid? agentId = null)
    {
        if (notification is PrinterActionsOffered offered && (agentId ?? _fixture.AgentId) == _fixture.AgentId)
        {
            _fixture.Link.ActionLists[offered.PrinterId] = CompleteList(offered.ActionIds);
        }

        _fixture.Link.Notify(agentId ?? _fixture.AgentId, notification);
        await Recorder.RecordQueuedAsync(CancellationToken.None);
    }

    private async Task Order(Guid printerId, IReadOnlyList<string> actionIds)
    {
        await using var context = _fixture.NewContext();
        (await context.Printers.SingleAsync(p => p.Id == printerId)).OrderActions(actionIds);
        await context.SaveChangesAsync();
    }

    private static PrinterActionsReply CompleteList(IReadOnlyList<string> ids) =>
        new(ids.Select(id => new PrinterActionDescriptor(id, id, PrinterActionKind.Button, PrinterActionDanger.Medium, [])).ToList())
        {
            IsComplete = true,
        };

    private async Task CountDays(int days)
    {
        for (var day = 0; day < days; day++)
        {
            _time.Advance(TimeSpan.FromDays(1));
            await Expiry.CountAsync(CancellationToken.None);
            // A second pass on the same day counts nothing more.
            await Expiry.CountAsync(CancellationToken.None);
        }
    }

    private async Task<Printer> Load(Guid printerId)
    {
        await using var context = _fixture.NewContext();
        return await context.Printers.AsNoTracking().SingleAsync(p => p.Id == printerId);
    }

    [Fact]
    public async Task Changes_to_actions_the_printer_left_out_on_30_online_days_are_forgotten_and_the_others_kept()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT", "macro:NEW"]));

        await CountDays(Data.Models.Printer.DaysBeforeMissingActionIsForgotten - 1);
        var waiting = await Load(printerId);
        Assert.Equal(["macro:OLD", "macro:KEPT"], waiting.ActionCustomizations.Select(c => c.ActionId));
        Assert.Equal([29, 29], waiting.Status!.MissingActions.Select(a => a.Days));

        await CountDays(1);

        var after = await Load(printerId);
        Assert.Equal(["macro:KEPT"], after.ActionCustomizations.Select(c => c.ActionId));
        Assert.Empty(after.HiddenActionIds);
        Assert.Equal(["macro:KEPT"], after.PinnedActionIds);
        Assert.Empty(after.UnpinnedActionIds);
        Assert.False(after.Status!.HasMissingActions);
    }

    [Fact]
    public async Task An_order_that_leaves_out_a_missing_action_neither_forgets_it_nor_restarts_its_count()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Order(printerId, ["macro:OLD", "macro:KEPT", "macro:NEW"]);
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT", "macro:NEW"]));
        await CountDays(15);

        await Order(printerId, ["macro:NEW", "macro:KEPT"]);
        await CountDays(Data.Models.Printer.DaysBeforeMissingActionIsForgotten - 16);

        var waiting = await Load(printerId);
        Assert.Contains("macro:OLD", waiting.ActionOrder);
        Assert.Contains(waiting.ActionCustomizations, c => c.ActionId == "macro:OLD");
        Assert.Equal(["macro:GONE"], waiting.HiddenActionIds);

        await CountDays(1);

        var after = await Load(printerId);
        Assert.Equal(["macro:NEW", "macro:KEPT"], after.ActionOrder);
        Assert.Equal(["macro:KEPT"], after.ActionCustomizations.Select(c => c.ActionId));
        Assert.Empty(after.HiddenActionIds);
    }

    [Fact]
    public async Task Incomplete_rediscovery_cannot_expire_a_previously_missing_macro()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        await CountDays(29);
        Assert.Equal([29, 29], (await Load(printerId)).Status!.MissingActions.Select(a => a.Days));

        _fixture.Link.ActionLists[printerId] = new PrinterActionsReply([]);
        await CountDays(1);

        var printer = await Load(printerId);
        Assert.Equal(["macro:OLD", "macro:KEPT"], printer.ActionCustomizations.Select(c => c.ActionId));
        Assert.Equal([29, 29], printer.Status!.MissingActions.Select(a => a.Days));
        Assert.Equal(["macro:GONE"], printer.HiddenActionIds);
        Assert.Equal(["macro:KEPT", "macro:GONE"], printer.PinnedActionIds);
        Assert.Equal(["macro:OLD"], printer.UnpinnedActionIds);
    }

    [Fact]
    public async Task A_restored_macro_is_kept_even_before_the_new_inventory_notification_arrives()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        await CountDays(29);

        _fixture.Link.ActionLists[printerId] = CompleteList(["macro:OLD", "macro:KEPT"]);
        await CountDays(1);

        var printer = await Load(printerId);
        Assert.Equal(["macro:OLD", "macro:KEPT"], printer.ActionCustomizations.Select(c => c.ActionId));
        Assert.Empty(printer.HiddenActionIds);
    }

    [Fact]
    public async Task Days_count_only_while_the_printer_is_online_and_an_action_offered_again_starts_over()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        await CountDays(10);

        await Report(new PrinterStateChanged(printerId, UniversalPrinterState.Idle, UniversalPrinterState.Offline, null, _time.GetUtcNow()));
        await CountDays(60);
        Assert.Equal([10, 10], (await Load(printerId)).Status!.MissingActions.Select(a => a.Days));

        await Report(new PrinterStateChanged(printerId, UniversalPrinterState.Offline, UniversalPrinterState.Idle, null, _time.GetUtcNow()));
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT", "macro:OLD"]));
        await CountDays(40);

        var printer = await Load(printerId);
        Assert.Equal(["macro:OLD", "macro:KEPT"], printer.ActionCustomizations.Select(c => c.ActionId));
        Assert.Empty(printer.HiddenActionIds);
    }

    [Fact]
    public async Task A_list_from_an_agent_that_does_not_run_the_printer_changes_nothing()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();

        await Report(new PrinterActionsOffered(printerId, []), agentId: Guid.NewGuid());

        Assert.False((await Load(printerId)).Status!.HasMissingActions);
    }

    [Fact]
    public async Task An_agent_that_never_answers_the_inventory_read_does_not_stall_the_pass()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        _time.Advance(TimeSpan.FromDays(1));
        var before = (await Load(printerId)).Status!.MissingActions.Select(a => a.Days).ToList();
        var release = new TaskCompletionSource();
        _fixture.Link.ActionListsHang = release.Task;

        var timeoutArmed = _time.NextTimerCreated();
        var pass = Expiry.CountAsync(CancellationToken.None);
        await timeoutArmed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(1));
        await pass.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(before, (await Load(printerId)).Status!.MissingActions.Select(a => a.Days));
        release.SetResult();
    }

    private sealed class FixedPolicy : IPermissionPolicy
    {
        private readonly HashSet<Permission> _granted;

        public FixedPolicy(IEnumerable<Permission> granted) => _granted = granted.ToHashSet();

        public IReadOnlySet<Permission> For(Role role) => _granted;
    }

    private async Task<IReadOnlyList<MissingPrinterAction>> Missing(Guid printerId, params Permission[] granted)
    {
        await using var context = _fixture.NewContext();
        return (await Settings(context, granted).Missing(_fixture.UserId, printerId, CancellationToken.None)).Actions;
    }

    private async Task Clear(Guid printerId, IReadOnlyList<string> actionIds, params Permission[] granted) =>
        await ClearReviewedAt((await Load(printerId)).Version, printerId, actionIds, granted);

    private async Task ClearReviewedAt(long version, Guid printerId, IReadOnlyList<string> actionIds, params Permission[] granted)
    {
        await using var context = _fixture.NewContext();
        await Settings(context, granted).ClearMissing(_fixture.UserId, printerId, actionIds, version, CancellationToken.None);
    }

    private PrinterActionSettingsService Settings(Data.OctaGridContext context, Permission[] granted) =>
        _fixture.ActionSettings(context, granted.Length == 0 ? null : new WorkspaceAccess(context, new FixedPolicy(granted)), _time);

    private async Task AssertNothingCleared(Guid printerId)
    {
        var printer = await Load(printerId);
        Assert.Equal(["macro:OLD", "macro:KEPT"], printer.ActionCustomizations.Select(c => c.ActionId));
        Assert.Equal(["macro:GONE"], printer.HiddenActionIds);
        Assert.Equal(["macro:KEPT", "macro:GONE"], printer.PinnedActionIds);
        Assert.Equal(["macro:OLD"], printer.UnpinnedActionIds);
    }

    [Fact]
    public async Task Missing_actions_are_listed_with_what_is_saved_and_cleared_without_waiting()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Order(printerId, ["macro:OLD", "macro:KEPT"]);
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));

        var missing = await Missing(printerId);

        Assert.Equal(
            [
                new MissingPrinterAction("macro:OLD") { Name = "Old", IsCustomized = true, IsUnpinned = true, IsOrdered = true },
                new MissingPrinterAction("macro:GONE") { IsHidden = true, IsPinned = true },
            ],
            missing);

        var before = await Load(printerId);
        await Clear(printerId, ["macro:OLD", "macro:GONE"]);

        var after = await Load(printerId);
        Assert.Equal(["macro:KEPT"], after.ActionCustomizations.Select(c => c.ActionId));
        Assert.Empty(after.HiddenActionIds);
        Assert.Equal(["macro:KEPT"], after.PinnedActionIds);
        Assert.Empty(after.UnpinnedActionIds);
        Assert.Equal(["macro:KEPT"], after.ActionOrder);
        Assert.False(after.Status!.HasMissingActions);
        Assert.NotEqual(before.Version, after.Version);
        Assert.Empty(await Missing(printerId));
    }

    [Fact]
    public async Task Only_the_actions_the_user_agreed_to_are_cleared()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));

        await Clear(printerId, ["macro:GONE"]);

        Assert.Equal(["macro:OLD"], (await Missing(printerId)).Select(a => a.ActionId));
        Assert.Contains((await Load(printerId)).ActionCustomizations, c => c.ActionId == "macro:OLD");
    }

    [Fact]
    public async Task Clearing_frees_the_slots_of_both_limits()
    {
        using var listening = Recorder.Start();
        var printerId = (await _fixture.CreatePrinter()).Id;
        await using (var context = _fixture.NewContext())
        {
            var printer = await context.Printers.SingleAsync(p => p.Id == printerId, TestContext.Current.CancellationToken);
            foreach (var i in Enumerable.Range(0, Data.Models.Printer.MaxHiddenActions))
            {
                printer.SetActionHidden($"macro:H{i}", true);
            }

            foreach (var i in Enumerable.Range(0, Data.Models.Printer.MaxActionCustomizations))
            {
                printer.CustomizeAction(new PrinterActionCustomization($"macro:C{i}", "C", null, null, null, null, null));
            }

            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await Report(new PrinterActionsOffered(printerId, ["macro:NEW"]));
        var missing = await Missing(printerId);
        Assert.Equal(Data.Models.Printer.MaxHiddenActions + Data.Models.Printer.MaxActionCustomizations, missing.Count);

        await Clear(printerId, missing.Select(a => a.ActionId).ToList());

        await using var after = _fixture.NewContext();
        var freed = await after.Printers.SingleAsync(p => p.Id == printerId, TestContext.Current.CancellationToken);
        freed.SetActionHidden("macro:NEW", true);
        freed.CustomizeAction(new PrinterActionCustomization("macro:NEW", "New", null, null, null, null, null));
        await after.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["macro:NEW"], (await Load(printerId)).HiddenActionIds);
    }

    [Fact]
    public async Task Actions_no_complete_list_left_out_are_not_missing()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterStateChanged(printerId, UniversalPrinterState.Idle, UniversalPrinterState.Offline, null, _time.GetUtcNow()));

        Assert.Empty(await Missing(printerId));
    }

    [Fact]
    public async Task Nothing_is_cleared_while_the_printer_cannot_list_all_its_actions()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        _fixture.Link.ActionLists[printerId] = new PrinterActionsReply([]);

        await Assert.ThrowsAsync<ValidationException>(() => Clear(printerId, ["macro:OLD", "macro:GONE"]));

        await AssertNothingCleared(printerId);
    }

    [Fact]
    public async Task Nothing_is_cleared_when_one_of_the_actions_is_back()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        _fixture.Link.ActionLists[printerId] = CompleteList(["macro:KEPT", "macro:OLD"]);

        await Assert.ThrowsAsync<ConflictException>(() => Clear(printerId, ["macro:OLD", "macro:GONE"]));

        await AssertNothingCleared(printerId);
    }

    [Fact]
    public async Task An_action_users_wrote_cannot_be_cleared_as_missing()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        string own;
        await using (var context = _fixture.NewContext())
        {
            var saved = await Settings(context, []).Save(
                _fixture.UserId, printerId, new UserPrinterAction(Guid.Empty, "Home", "G28", PrinterActionDanger.Medium, [UniversalPrinterState.Idle]), CancellationToken.None);
            own = UserPrinterActionRules.ActionIdOf(saved.Id);
        }

        await Assert.ThrowsAsync<ConflictException>(() => Clear(printerId, [own]));
    }

    [Fact]
    public async Task An_agent_that_never_answers_ends_the_clearing_without_a_change()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        var release = new TaskCompletionSource();
        _fixture.Link.ActionListsHang = release.Task;

        var timeoutArmed = _time.NextTimerCreated();
        var clearing = Clear(printerId, ["macro:OLD", "macro:GONE"]);
        await timeoutArmed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(1));

        await Assert.ThrowsAsync<AgentUnavailableException>(() => clearing.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        release.SetResult();
        await AssertNothingCleared(printerId);
    }

    [Theory]
    [InlineData(Permission.ManagePrinters)]
    [InlineData(Permission.SendCommands)]
    public async Task One_of_the_two_permissions_neither_lists_nor_clears(Permission only)
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        _fixture.Link.Sent.Clear();

        await Assert.ThrowsAsync<ForbiddenException>(() => Missing(printerId, Permission.View, only));
        await Assert.ThrowsAsync<ForbiddenException>(() => Clear(printerId, ["macro:OLD"], Permission.View, only));

        Assert.Empty(_fixture.Link.Sent);
        await AssertNothingCleared(printerId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_is_cleared_when_an_action_is_back_or_changed_after_the_agent_listed_them(bool back)
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        var release = new TaskCompletionSource();
        _fixture.Link.ActionListsHang = release.Task;

        // The held answer was read before the change below.
        var clearing = Clear(printerId, ["macro:OLD", "macro:GONE"]);
        if (back)
        {
            await Report(new PrinterActionsOffered(printerId, ["macro:KEPT", "macro:OLD"]));
        }
        else
        {
            await using var context = _fixture.NewContext();
            await Settings(context, []).SaveOverride(
                _fixture.UserId, printerId, new PrinterActionOverride("macro:OLD") { Name = "Renamed" }, CancellationToken.None);
        }

        release.SetResult();

        await Assert.ThrowsAsync<ConflictException>(() => clearing.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        var printer = await Load(printerId);
        Assert.Contains(printer.ActionCustomizations, c => c.ActionId == "macro:OLD");
        Assert.Equal(["macro:GONE"], printer.HiddenActionIds);
    }

    [Fact]
    public async Task Nothing_is_cleared_when_the_settings_changed_after_the_user_reviewed_them()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        MissingPrinterActions reviewed;
        await using (var context = _fixture.NewContext())
        {
            reviewed = await Settings(context, []).Missing(_fixture.UserId, printerId, CancellationToken.None);
        }

        await using (var context = _fixture.NewContext())
        {
            await Settings(context, []).SaveOverride(
                _fixture.UserId, printerId, new PrinterActionOverride("macro:OLD") { Name = "Renamed" }, CancellationToken.None);
        }

        _fixture.Link.Sent.Clear();
        await Assert.ThrowsAsync<ConflictException>(
            () => ClearReviewedAt(reviewed.PrinterVersion, printerId, reviewed.Actions.Select(a => a.ActionId).ToList()));

        Assert.Empty(_fixture.Link.Sent);
        Assert.Contains((await Load(printerId)).ActionCustomizations, c => c is { ActionId: "macro:OLD", Name: "Renamed" });
    }

    [Fact]
    public async Task The_agent_gets_the_saved_printer_before_it_is_asked_what_the_printer_offers()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        _fixture.Link.Sent.Clear();

        await Clear(printerId, ["macro:OLD", "macro:GONE"]);

        Assert.Equal([typeof(ApplyPrinterProfilesRequest), typeof(GetPrinterActionsRequest)], _fixture.Link.Sent.Select(s => s.Request.GetType()));
        Assert.Equal([printerId], ((ApplyPrinterProfilesRequest)_fixture.Link.Sent[0].Request).Profiles.Select(p => p.PrinterId));
    }

    [Fact]
    public async Task Nothing_is_cleared_when_the_agent_does_not_take_the_saved_printer()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        _fixture.Link.Refused = typeof(ApplyPrinterProfilesRequest);

        await Assert.ThrowsAsync<ValidationException>(() => Clear(printerId, ["macro:OLD", "macro:GONE"]));

        await AssertNothingCleared(printerId);
    }

    [Fact]
    public async Task Nothing_is_cleared_when_one_of_the_actions_is_no_longer_recorded_as_missing()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT", "macro:OLD"]));

        // Removed again, which the backend has not recorded yet.
        _fixture.Link.ActionLists[printerId] = CompleteList(["macro:KEPT"]);

        await Assert.ThrowsAsync<ConflictException>(() => Clear(printerId, ["macro:OLD", "macro:GONE"]));

        await AssertNothingCleared(printerId);
    }

    [Fact]
    public async Task An_agent_that_never_takes_the_saved_printer_ends_the_clearing_without_a_change()
    {
        using var listening = Recorder.Start();
        var printerId = await PrinterWithChangedActions();
        await Report(new PrinterActionsOffered(printerId, ["macro:KEPT"]));
        var release = new TaskCompletionSource();
        _fixture.Link.ProfilesHang = release.Task;

        var timeoutArmed = _time.NextTimerCreated();
        var clearing = Clear(printerId, ["macro:OLD", "macro:GONE"]);
        await timeoutArmed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(1));

        await Assert.ThrowsAsync<AgentUnavailableException>(() => clearing.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        release.SetResult();
        await AssertNothingCleared(printerId);
    }
}
