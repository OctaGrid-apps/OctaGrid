using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Controls;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Client.Tests;

/// <summary>New conditions and events are marked in the colour of how serious they are, whatever the printer is doing.</summary>
[Collection(UiCollection.Name)]
public class ConditionSeverityColourTests
{
    private static Color Expected(StyledElement host, PrinterSeverity severity)
    {
        Assert.True(Application.Current!.TryFindResource($"Severity.{severity}.Foreground", host.ActualThemeVariant, out var brush));
        return ((ISolidColorBrush)brush!).Color;
    }

    private static Color? ColourOf(IBrush? brush) => (brush as ISolidColorBrush)?.Color;

    private static PrinterCondition Condition(PrinterSeverity severity, int minute = 0) =>
        new("c", severity, "Look at this") { Since = DateTimeOffset.UnixEpoch.AddMinutes(minute) };

    [Fact]
    public async Task The_card_shows_no_message_only_a_dot_in_the_colour_of_a_new_warning_or_error()
    {
        await HeadlessUi.Run(() =>
        {
            var item = new PrinterStatusWidget { Id = Guid.NewGuid(), Name = "H2D", State = UniversalPrinterState.Printing };
            var card = new PrinterDashboardCard
            {
                DataContext = new PrinterDashboardCardViewModel(item, new DesignPrinterCommandsClient(), new ByteArrayImageCache())
            };
            var window = new Window { Content = card, Width = 400, Height = 500 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var dot = card.GetVisualDescendants().OfType<Ellipse>().Single(e => e.Classes.Contains("unseen-dot"));

            item.SetConditions([Condition(PrinterSeverity.Info)]);
            Dispatcher.UIThread.RunJobs();
            Assert.False(dot.IsVisible);

            foreach (var severity in new[] { PrinterSeverity.Warning, PrinterSeverity.Error })
            {
                item.SetConditions([Condition(severity)]);
                Dispatcher.UIThread.RunJobs();
                Assert.True(dot.IsVisible);
                Assert.Equal(Expected(card, severity), ColourOf(dot.Fill));
            }

            Assert.DoesNotContain(card.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Look at this");

            window.RequestedThemeVariant = window.ActualThemeVariant == ThemeVariant.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Expected(card, PrinterSeverity.Error), ColourOf(dot.Fill));

            item.MarkConditionsSeen();
            Dispatcher.UIThread.RunJobs();
            Assert.False(dot.IsVisible);
            window.Close();
        });
    }

    [Fact]
    public async Task The_events_tab_shows_the_dot_until_it_is_opened_and_the_page_shows_no_message()
    {
        await HeadlessUi.Run(() =>
        {
            var (page, _, item) = PrinterPageTabsTests.Create(state: UniversalPrinterState.Printing);
            var view = new PrinterPageView { DataContext = page };
            var window = new Window { Content = view, Width = 900, Height = 600 };
            window.Show();
            item.SetConditions([Condition(PrinterSeverity.Warning, 1)]);
            Dispatcher.UIThread.RunJobs();
            var dot = view.GetVisualDescendants().OfType<Ellipse>().Single(e => e.Classes.Contains("unseen-dot"));

            Assert.True(dot.IsVisible);
            Assert.Equal(Expected(view, PrinterSeverity.Warning), ColourOf(dot.Fill));
            Assert.Equal("Events (new warning)", AutomationProperties.GetName(dot.FindAncestorOfType<TabItem>()!));
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Look at this");

            page.SelectedTabIndex = (int)PrinterPageTab.Events;
            Dispatcher.UIThread.RunJobs();

            Assert.False(dot.IsVisible);
            window.Close();
            page.Stop();
        });
    }

    [Fact]
    public async Task What_appears_is_seen_only_while_the_events_tab_is_open()
    {
        await HeadlessUi.Run(() =>
        {
            var (page, _, item) = PrinterPageTabsTests.Create();
            page.SelectedTabIndex = (int)PrinterPageTab.Events;
            item.SetConditions([Condition(PrinterSeverity.Warning, 1)]);
            Assert.Null(item.UnseenSeverity);

            page.SelectedTabIndex = (int)PrinterPageTab.Overview;
            Assert.Null(item.UnseenSeverity);

            item.SetConditions([Condition(PrinterSeverity.Error, 2)]);
            page.Stop();
            Assert.Equal(PrinterSeverity.Error, item.UnseenSeverity);
        });
    }

    [Fact]
    public async Task Events_that_could_not_be_loaded_keep_the_dot_until_a_retry_shows_them()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (page, commands, item) = PrinterPageTabsTests.Create();
            item.SetConditions([Condition(PrinterSeverity.Warning, 1)]);
            commands.EventsFailure = new AgentUnavailableException(Guid.NewGuid(), "The agent cannot be reached.");

            page.SelectedTabIndex = (int)PrinterPageTab.Events;
            item.SetConditions([Condition(PrinterSeverity.Error, 2)]);
            Assert.Equal(PrinterSeverity.Error, item.UnseenSeverity);

            commands.EventsFailure = null;
            await page.PrinterEvents.LoadCommand.ExecuteAsync(null);

            Assert.Null(item.UnseenSeverity);
            page.Stop();
        });
    }

    [Fact]
    public async Task The_cards_events_dialog_clears_the_dot_for_what_it_shows_while_it_is_open()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (page, _, item) = PrinterPageTabsTests.Create();
            page.Stop();
            item.SetConditions([Condition(PrinterSeverity.Warning, 1)]);
            page.Card.ShowEventsDialog = async events =>
            {
                await events.LoadCommand.ExecuteAsync(null);
                Assert.Null(item.UnseenSeverity);

                item.SetConditions([Condition(PrinterSeverity.Error, 2)]);
                events.Stop();
            };

            await page.Card.ShowEventsCommand.ExecuteAsync(null);
            Assert.Null(item.UnseenSeverity);

            item.SetConditions([Condition(PrinterSeverity.Error, 3)]);
            Assert.Equal(PrinterSeverity.Error, item.UnseenSeverity);
        });
    }

    [Fact]
    public async Task Events_that_arrive_after_the_dialog_was_closed_keep_the_dot()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (page, commands, item) = PrinterPageTabsTests.Create();
            page.Stop();
            item.SetConditions([Condition(PrinterSeverity.Error, 1)]);
            var answer = new TaskCompletionSource();
            commands.EventsGate = answer.Task;
            var load = Task.CompletedTask;
            page.Card.ShowEventsDialog = events =>
            {
                load = events.LoadCommand.ExecuteAsync(null);
                events.Stop();
                return Task.CompletedTask;
            };

            await page.Card.ShowEventsCommand.ExecuteAsync(null);
            answer.SetResult();
            await load;

            Assert.Equal(PrinterSeverity.Error, item.UnseenSeverity);
        });
    }

    [Fact]
    public async Task Closing_the_dialog_while_it_catches_up_keeps_the_dot()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (page, commands, item) = PrinterPageTabsTests.Create();
            page.Stop();
            var answer = new TaskCompletionSource();
            page.Card.ShowEventsDialog = async events =>
            {
                await events.LoadCommand.ExecuteAsync(null);
                commands.EventsGate = answer.Task;
                // Not the next event after the loaded ones, so the list asks the agent for what it missed.
                var missed = new PrinterEvent(5, DateTimeOffset.UnixEpoch, PrinterSeverity.Error, "c", "Look at this");
                WeakReferenceMessenger.Default.Send(
                    new PrinterEventData(new PrinterEventRecorded(item.Id, commands.EventsHistoryId, missed)), item.Id);
                Assert.True(events.IsLoading);
                item.SetConditions([Condition(PrinterSeverity.Error, 1)]);

                events.Stop();
                answer.SetResult();
                while (events.IsLoading)
                {
                    await Task.Yield();
                }
            };

            await page.Card.ShowEventsCommand.ExecuteAsync(null);

            Assert.Equal(PrinterSeverity.Error, item.UnseenSeverity);
        });
    }

    [Fact]
    public async Task A_condition_that_appears_on_the_open_events_tab_is_new_until_the_events_were_read_again()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (page, commands, item) = PrinterPageTabsTests.Create();
            page.SelectedTabIndex = (int)PrinterPageTab.Events;
            var requests = commands.EventRequests;
            var answer = new TaskCompletionSource();
            commands.EventsGate = answer.Task;

            item.SetConditions([Condition(PrinterSeverity.Warning, 1)]);
            Assert.Equal(PrinterSeverity.Warning, item.UnseenSeverity);
            Assert.Equal(requests + 1, commands.EventRequests);

            // As serious as the first, and reported after the running request was sent: it needs a request of its own.
            item.SetConditions([Condition(PrinterSeverity.Warning, 1), new PrinterCondition("other", PrinterSeverity.Warning, "Look there")]);
            answer.SetResult();
            await WaitUntilLoadedAsync(page.PrinterEvents);

            Assert.Equal(requests + 2, commands.EventRequests);
            Assert.Null(item.UnseenSeverity);

            // The same conditions again, as every snapshot repeats them, ask for nothing.
            item.SetConditions([Condition(PrinterSeverity.Warning, 1), new PrinterCondition("other", PrinterSeverity.Warning, "Look there")]);
            Assert.Equal(requests + 2, commands.EventRequests);
            page.Stop();
        });
    }

    [Fact]
    public async Task Coming_back_to_the_events_tab_reads_the_events_again_before_the_dot_goes()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (page, commands, item) = PrinterPageTabsTests.Create();
            page.SelectedTabIndex = (int)PrinterPageTab.Events;
            page.SelectedTabIndex = (int)PrinterPageTab.Overview;
            item.SetConditions([Condition(PrinterSeverity.Error, 1)]);
            var answer = new TaskCompletionSource();
            commands.EventsGate = answer.Task;

            page.SelectedTabIndex = (int)PrinterPageTab.Events;
            Assert.Equal(PrinterSeverity.Error, item.UnseenSeverity);

            answer.SetResult();
            await WaitUntilLoadedAsync(page.PrinterEvents);
            Assert.Null(item.UnseenSeverity);
            page.Stop();
        });
    }

    [Fact]
    public async Task Closing_the_dialog_before_a_new_condition_is_listed_keeps_the_dot()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (page, commands, item) = PrinterPageTabsTests.Create();
            page.Stop();
            var answer = new TaskCompletionSource();
            page.Card.ShowEventsDialog = async events =>
            {
                await events.LoadCommand.ExecuteAsync(null);
                commands.EventsGate = answer.Task;
                item.SetConditions([Condition(PrinterSeverity.Error, 1)]);
                events.Stop();
            };

            await page.Card.ShowEventsCommand.ExecuteAsync(null);
            answer.SetResult();

            Assert.Equal(PrinterSeverity.Error, item.UnseenSeverity);
        });
    }

    private static async Task WaitUntilLoadedAsync(PrinterEventsViewModel events)
    {
        while (events.IsLoading)
        {
            await Task.Yield();
        }
    }

    [Fact]
    public async Task Event_messages_line_up_whatever_their_severity()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var events = new PrinterEventsViewModel(Guid.NewGuid(), "H2D", new DesignPrinterCommandsClient());
            var panel = new PrinterEventsPanel { DataContext = events };
            var window = new Window { Content = panel, Width = 600, Height = 600 };
            window.Show();
            await events.LoadCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            var badges = panel.GetVisualDescendants().OfType<Badge>().ToList();

            Assert.Equal(3, badges.Select(b => b.Content).Distinct().Count());
            Assert.Single(badges.Select(b => b.Bounds.Width).Distinct());
            window.Close();
        });
    }

    [Fact]
    public async Task Each_badge_in_the_events_list_takes_the_colour_of_its_own_severity()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var events = new PrinterEventsViewModel(Guid.NewGuid(), "H2D", new DesignPrinterCommandsClient());
            var panel = new PrinterEventsPanel { DataContext = events };
            var window = new Window { Content = panel, Width = 600, Height = 600 };
            window.Show();
            await events.LoadCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            var badges = panel.GetVisualDescendants().OfType<Badge>().ToList();

            Assert.Equal(["Error", "Info", "Warning", "Info"], badges.Select(b => (string)b.Content!));
            Assert.All(badges, b => Assert.Equal(Expected(panel, Enum.Parse<PrinterSeverity>((string)b.Content!)), ColourOf(b.Foreground)));
            window.Close();
        });
    }
}
