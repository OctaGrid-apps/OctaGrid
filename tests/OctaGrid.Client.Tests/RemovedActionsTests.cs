using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Dialogs;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>Reviewing and clearing what is saved about actions the printer no longer offers, from the Actions card's edit mode.</summary>
[Collection(UiCollection.Name)]
public class RemovedActionsTests
{
    private static readonly MissingPrinterAction Old = new("macro:OLD") { Name = "Old purge", IsCustomized = true, IsOrdered = true };
    private static readonly MissingPrinterAction Gone = new("macro:GONE") { IsHidden = true, IsPinned = true };

    private static (PrinterActionsViewModel Actions, PrinterPageTabsTests.FakeCommands Commands, List<RemovedActionsViewModel> Asked) Create(
        bool confirm = true, INotificationService? notifications = null, params Permission[] granted)
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        commands.Missing.AddRange([Old, Gone]);
        var permissions = granted.Length == 0
            ? null
            : new WorkspacePermissions(new ApplicationState(new InMemorySettingsStore())
            {
                SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = granted },
            });
        var asked = new List<RemovedActionsViewModel>();
        var actions = new PrinterActionsViewModel(Guid.NewGuid(), commands, permissions, notifications: notifications)
        {
            AskToClearRemoved = (_, dialog) =>
            {
                asked.Add(dialog);
                return Task.FromResult(confirm);
            },
        };
        return (actions, commands, asked);
    }

    [Fact]
    public void Removed_actions_are_mentioned_only_in_edit_mode()
    {
        var (actions, commands, _) = Create();
        Assert.False(actions.HasRemovedActions);
        Assert.Equal(0, commands.MissingRequests);

        actions.IsEditing = true;

        Assert.True(actions.HasRemovedActions);
        Assert.Equal("2 removed actions still have saved settings", actions.RemovedActionsNotice);

        actions.IsEditing = false;
        Assert.False(actions.HasRemovedActions);
    }

    [Theory]
    [InlineData(Permission.ManagePrinters)]
    [InlineData(Permission.SendCommands)]
    public async Task A_user_with_one_of_the_two_permissions_is_not_offered_to_clear(Permission only)
    {
        var (actions, commands, asked) = Create(granted: [Permission.View, only]);

        actions.IsEditing = true;
        await actions.ReviewRemovedActionsCommand.ExecuteAsync(null);

        Assert.False(actions.HasRemovedActions);
        Assert.Equal(0, commands.MissingRequests);
        Assert.Empty(asked);
    }

    [Theory]
    [InlineData(Permission.ManagePrinters)]
    [InlineData(Permission.SendCommands)]
    public async Task Losing_a_permission_hides_the_removed_actions_and_getting_it_back_shows_them(Permission lost)
    {
        await HeadlessUi.Run(() =>
        {
            Workspace With(params Permission[] granted) => new() { Id = Guid.NewGuid(), Name = "Lab", Permissions = granted };
            var state = new ApplicationState(new InMemorySettingsStore())
            {
                SelectedWorkspace = With(Permission.View, Permission.ManagePrinters, Permission.SendCommands),
            };
            var (page, commands, _) = PrinterPageTabsTests.Create(ConnectorCapabilities.Actions, permissions: new WorkspacePermissions(state));
            commands.Missing.AddRange([Old, Gone]);
            var view = new PrinterPageView { DataContext = page };
            var window = new Window { Content = view, Width = 900, Height = 900 };
            window.Show();
            page.PrinterActions.IsEditing = true;
            Dispatcher.UIThread.RunJobs();
            var review = view.FindControl<Button>("ReviewRemovedActions")!;
            Assert.True(review.IsEffectivelyVisible);

            state.SelectedWorkspace = With([.. new[] { Permission.View, Permission.ManagePrinters, Permission.SendCommands }.Where(p => p != lost)]);
            Dispatcher.UIThread.RunJobs();
            Assert.False(review.IsEffectivelyVisible);

            state.SelectedWorkspace = With(Permission.View, Permission.ManagePrinters, Permission.SendCommands);
            Dispatcher.UIThread.RunJobs();
            Assert.True(review.IsEffectivelyVisible);

            page.Stop();
            var requests = commands.MissingRequests;
            state.SelectedWorkspace = With(Permission.View, Permission.ManagePrinters, Permission.SendCommands);
            Assert.Equal(requests, commands.MissingRequests);
            window.Close();
        });
    }

    [Fact]
    public async Task Confirming_clears_exactly_the_actions_shown()
    {
        var (actions, commands, asked) = Create();
        commands.PrinterVersion = 7;
        actions.IsEditing = true;

        await actions.ReviewRemovedActionsCommand.ExecuteAsync(null);

        Assert.Equal(["Old purge", "macro:GONE"], Assert.Single(asked).Actions.Select(a => a.Name));
        Assert.Equal(["Customized, place in the order", "Hidden, pinned"], asked[0].Actions.Select(a => a.Saved));
        Assert.Equal([true, false], asked[0].Actions.Select(a => a.HasOwnName));
        Assert.Equal(["macro:OLD", "macro:GONE"], Assert.Single(commands.Cleared));
        Assert.Equal([7], commands.ClearedVersions);
        Assert.False(actions.HasRemovedActions);
    }

    [Fact]
    public async Task Cancelling_clears_nothing()
    {
        var (actions, commands, _) = Create(confirm: false);
        actions.IsEditing = true;

        await actions.ReviewRemovedActionsCommand.ExecuteAsync(null);

        Assert.Empty(commands.Cleared);
        Assert.True(actions.HasRemovedActions);
    }

    [Fact]
    public async Task A_refused_clearing_is_reported_and_the_count_read_again()
    {
        var notifications = new PrinterPageTabsTests.RecordingNotifications();
        var (actions, commands, _) = Create(notifications: notifications);
        actions.IsEditing = true;
        commands.ClearFailure = new ConflictException();
        commands.Missing.Remove(Gone);

        await actions.ReviewRemovedActionsCommand.ExecuteAsync(null);

        Assert.Contains(notifications.Errors, e => e.Title == "Nothing was cleared");
        Assert.Equal("1 removed action still has saved settings", actions.RemovedActionsNotice);
    }

    [Fact]
    public async Task A_change_saved_elsewhere_updates_the_count_in_edit_mode()
    {
        var (actions, commands, _) = Create();
        actions.IsEditing = true;
        commands.Missing.Clear();

        await actions.RefreshPinsAsync();

        Assert.False(actions.HasRemovedActions);
    }

    [Fact]
    public async Task The_page_shows_the_review_button_in_edit_mode_and_the_dialog_lists_the_actions()
    {
        await HeadlessUi.Run(() =>
        {
            var (page, commands, _) = PrinterPageTabsTests.Create(ConnectorCapabilities.Actions);
            commands.Missing.AddRange([Old, Gone]);
            var view = new PrinterPageView { DataContext = page };
            var window = new Window { Content = view, Width = 900, Height = 900 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var review = view.FindControl<Button>("ReviewRemovedActions")!;
            Assert.False(review.IsEffectivelyVisible);

            page.PrinterActions.IsEditing = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(review.IsEffectivelyVisible);
            window.Close();
            page.Stop();

            var dialog = new Window { Content = new RemovedActionsView { DataContext = new RemovedActionsViewModel([Old, Gone]) } };
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            var texts = dialog.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            Assert.Contains("Old purge", texts);
            Assert.Contains("macro:OLD", texts);
            Assert.Single(texts, "macro:GONE");
            Assert.Contains("Hidden, pinned", texts);
            dialog.Close();
        });
    }
}
