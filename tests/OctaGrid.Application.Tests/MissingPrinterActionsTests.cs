using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Events;
using OctaGrid.Application.Services;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Notifications;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Testing;

namespace OctaGrid.Application.Tests;

/// <summary>
/// What users changed about an action the printer no longer offers (a renamed or removed macro) is forgotten once the
/// printer has been online on 30 days without it, as its agent reports the actions it offers.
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
}
