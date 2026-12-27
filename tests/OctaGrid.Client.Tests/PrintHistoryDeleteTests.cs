using System.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Client.Tests;

/// <summary>
/// Deleting from the print history: one print or the chosen ones, or every ended print; always after the user
/// confirms, never a running print, and what failed is said.
/// </summary>
public class PrintHistoryDeleteTests
{
    private readonly PrintHistoryViewModelTests.FakeHistory _history = new();
    private readonly PrinterPageTabsTests.RecordingNotifications _notifications = new();
    private readonly List<string> _questions = [];
    private readonly ApplicationState _state = new(new InMemorySettingsStore(new ClientSettings()))
    {
        SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab" },
    };

    private bool _confirms = true;

    private async Task<PrintHistoryViewModel> Loaded(WorkspacePermissions? permissions = null)
    {
        var page = new PrintHistoryViewModel(_history, _state, new ByteArrayImageCache(), permissions: permissions, notifications: _notifications)
        {
            AskToConfirm = (_, question, _, _) =>
            {
                _questions.Add(question);
                return Task.FromResult(_confirms);
            },
            IsStatisticsExpanded = true,
        };
        await page.LoadDataCommand.ExecuteAsync(null);
        await page.Reloading;
        return page;
    }

    [Fact]
    public async Task Deleting_the_chosen_prints_asks_first_then_deletes_them_and_reads_the_statistics_again()
    {
        _history.Add(3);
        var page = await Loaded();
        var chosen = page.Jobs.Take(2).ToList();
        var kept = page.Jobs[2].Job.Id;
        chosen.ForEach(row => row.IsSelected = true);
        Assert.Equal("2 prints selected", page.SelectionText);
        var statisticsReads = _history.StatisticsQueries.Count;

        await page.DeleteSelectedCommand.ExecuteAsync(null);
        await page.Reloading;

        Assert.Contains("Delete 2 prints", Assert.Single(_questions));
        Assert.Equal(chosen.Select(r => r.Job.Id), Assert.Single(_history.DeleteRequests).JobIds);
        Assert.Equal(kept, Assert.Single(page.Jobs).Job.Id);
        Assert.False(page.HasSelection);
        Assert.Equal(statisticsReads + 1, _history.StatisticsQueries.Count);
        Assert.Equal("Prints deleted", Assert.Single(_notifications.Successes).Title);
    }

    [Fact]
    public async Task Choosing_a_print_from_its_menu_starts_choosing_and_a_running_print_offers_no_delete()
    {
        _history.Add(1);
        _history.AddRunning();
        var page = await Loaded();
        var ended = page.Jobs.Single(r => r.CanDelete);
        var running = page.Jobs.Single(r => !r.CanDelete);
        Assert.False(page.HasSelection);
        Assert.True(ended.ShowsSelect && ended.ShowsDelete);
        Assert.False(running.ShowsSelect || running.ShowsDelete);

        ended.SelectCommand.Execute(null);

        Assert.True(page.HasSelection);
        Assert.False(ended.ShowsSelect);
        Assert.Equal("1 print selected", page.SelectionText);
    }

    [Fact]
    public async Task A_user_who_may_not_delete_from_the_history_is_offered_neither_select_nor_delete()
    {
        _history.Add(1);
        _state.SelectedWorkspace!.Permissions = [Permission.View, Permission.ControlPrint];

        var row = (await Loaded(new WorkspacePermissions(_state))).Jobs.Single();

        Assert.False(row.ShowsDelete || row.ShowsSelect);
    }

    [Fact]
    public async Task A_print_deleted_elsewhere_leaves_the_list_even_below_the_first_page()
    {
        _history.Add(GetPrintHistoryQuery.DefaultLimit + 10);
        var page = await Loaded();
        await page.LoadMoreCommand.ExecuteAsync(null);
        var below = page.Jobs[^3].Job.Id;

        _history.DeleteElsewhere(below);
        WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(new EntityChanged(EntityTypes.PrintJob, below, 2, ChangeKind.Deleted, _state.SelectedWorkspace!.Id)));
        await page.Reloading;

        Assert.Equal(GetPrintHistoryQuery.DefaultLimit + 9, page.Jobs.Count);
        Assert.DoesNotContain(page.Jobs, row => row.Job.Id == below);
        page.Stop();
    }

    [Fact]
    public async Task Deleting_a_print_already_deleted_elsewhere_says_so_instead_of_claiming_it()
    {
        _history.Add(1);
        var page = await Loaded();
        _history.DeleteElsewhere(page.Jobs[0].Job.Id);

        await page.DeleteJobCommand.ExecuteAsync(page.Jobs[0]);

        Assert.Empty(_notifications.Successes);
        Assert.Equal("Already deleted", Assert.Single(_notifications.Infos).Title);
        Assert.Empty(page.Jobs);
    }

    [Fact]
    public async Task A_cancelled_clear_reads_the_page_again_because_part_of_it_may_be_done()
    {
        _history.Add(2);
        var page = await Loaded();
        var statisticsReads = _history.StatisticsQueries.Count;
        _history.ClearFails = new OperationCanceledException();

        await page.ClearHistoryCommand.ExecuteAsync(null);
        await page.Reloading;

        Assert.Equal(statisticsReads + 1, _history.StatisticsQueries.Count);
        Assert.Empty(_notifications.Errors);
    }

    [Fact]
    public async Task The_row_menu_follows_a_change_of_the_users_permissions()
    {
        _history.Add(1);
        var permissions = new WorkspacePermissions(_state);
        var page = await Loaded(permissions);
        var row = page.Jobs.Single();
        var changed = new List<string?>();
        ((INotifyPropertyChanged)row).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(row.ShowsDelete);

        _state.SelectedWorkspace = new Workspace { Id = _state.SelectedWorkspace!.Id, Name = "Lab", Permissions = [Permission.View] };

        Assert.False(row.ShowsDelete);
        Assert.Contains(nameof(row.ShowsDelete), changed);
        Assert.Contains(nameof(row.HasActions), changed);
        page.Stop();
    }

    [Fact]
    public async Task Cancelling_the_question_deletes_nothing()
    {
        _history.Add(2);
        var page = await Loaded();
        _confirms = false;

        await page.DeleteJobCommand.ExecuteAsync(page.Jobs[0]);
        page.SelectAllCommand.Execute(null);
        await page.DeleteSelectedCommand.ExecuteAsync(null);
        await page.ClearHistoryCommand.ExecuteAsync(null);

        Assert.Equal(3, _questions.Count);
        Assert.Empty(_history.DeleteRequests);
        Assert.Equal(2, page.Jobs.Count);
    }

    [Fact]
    public async Task A_running_print_cannot_be_chosen_or_deleted()
    {
        _history.Add(2);
        _history.AddRunning();
        var page = await Loaded();
        var running = page.Jobs.Single(r => r.Job.Outcome is null);
        Assert.True(page.CanSelectAll);

        page.SelectAllCommand.Execute(null);
        await page.DeleteJobCommand.ExecuteAsync(running);

        Assert.False(running.IsSelected);
        Assert.Equal(2, page.SelectedCount);
        Assert.False(page.CanSelectAll);
        Assert.Empty(_questions);
        Assert.Empty(_history.DeleteRequests);
    }

    [Fact]
    public async Task A_delete_the_backend_refuses_says_why_and_keeps_the_prints()
    {
        _history.Add(1);
        var page = await Loaded();
        _history.DeleteFails = new ValidationException("JobIds", "A print that is still running cannot be deleted. Delete it once it ends.");

        await page.DeleteJobCommand.ExecuteAsync(page.Jobs[0]);

        Assert.Equal(("Print not deleted", "A print that is still running cannot be deleted. Delete it once it ends."), Assert.Single(_notifications.Errors));
        Assert.Single(page.Jobs);
        Assert.False(page.IsDeleting);
    }

    [Fact]
    public async Task Clearing_the_history_deletes_every_ended_print_and_says_which_were_kept()
    {
        _history.Add(2);
        _history.AddRunning();
        var page = await Loaded();

        await page.ClearHistoryCommand.ExecuteAsync(null);
        await page.Reloading;

        Assert.Contains("every ended print of Lab", Assert.Single(_questions));
        Assert.Equal(("Print history cleared", "2 prints deleted. 1 print still running kept."), Assert.Single(_notifications.Successes));
        Assert.Equal("running.gcode", Assert.Single(page.Jobs).FileName);
    }

    [Fact]
    public async Task A_printers_history_offers_no_clearing_of_every_printers_prints()
    {
        var page = await Loaded();

        var printers = page.ForPrinter(Guid.NewGuid(), "Voron");

        Assert.True(page.CanClearHistory);
        Assert.False(printers.CanClearHistory);
        printers.Stop();
    }
}
