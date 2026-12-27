using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.Tests;

[Collection(UiCollection.Name)]
public class ToastTests
{
    private static readonly Point AwayFromToasts = new(1, 599);

    [Fact]
    public async Task A_toast_closes_after_its_display_time()
    {
        await HeadlessUi.Run(() =>
        {
            var clock = new ManualClock();
            var (window, card) = ShowToast(clock);

            clock.Advance(TimeSpan.FromSeconds(4.9));
            Dispatcher.UIThread.RunJobs();
            Assert.False(card.IsClosing);

            clock.Advance(TimeSpan.FromSeconds(0.1));
            Dispatcher.UIThread.RunJobs();
            Assert.True(card.IsClosing);
            window.Close();
        });
    }

    [Fact]
    public async Task A_toast_stays_open_while_the_pointer_is_over_it_and_closes_after_the_rest_of_its_time()
    {
        await HeadlessUi.Run(() =>
        {
            var clock = new ManualClock();
            var (window, card) = ShowToast(clock);

            clock.Advance(TimeSpan.FromSeconds(2));
            window.MouseMove(CenterOf(card, window));
            Dispatcher.UIThread.RunJobs();
            clock.Advance(TimeSpan.FromSeconds(10));
            Dispatcher.UIThread.RunJobs();
            Assert.False(card.IsClosing);

            window.MouseMove(AwayFromToasts);
            Dispatcher.UIThread.RunJobs();
            clock.Advance(TimeSpan.FromSeconds(2.9));
            Dispatcher.UIThread.RunJobs();
            Assert.False(card.IsClosing);

            clock.Advance(TimeSpan.FromSeconds(0.1));
            Dispatcher.UIThread.RunJobs();
            Assert.True(card.IsClosing);
            window.Close();
        });
    }

    [Fact]
    public async Task A_toast_shows_a_bar_that_drains_with_its_time_and_holds_while_the_pointer_is_over_it()
    {
        await HeadlessUi.Run(() =>
        {
            var clock = new ManualClock();
            var (window, card) = ShowToast(clock);
            window.UpdateLayout();
            var bar = card.GetVisualDescendants().OfType<ProgressBar>().Single(b => b.IsVisible);
            Assert.Equal(1, bar.Value, 2);

            clock.Advance(TimeSpan.FromSeconds(2.5));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0.5, bar.Value, 1);

            window.MouseMove(CenterOf(card, window));
            Dispatcher.UIThread.RunJobs();
            var held = bar.Value;
            clock.Advance(TimeSpan.FromSeconds(1));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(held, bar.Value, 2);
            window.Close();
        });
    }

    [Fact]
    public async Task A_long_title_and_message_are_shown_in_full_on_several_lines()
    {
        await HeadlessUi.Run(() =>
        {
            var title = string.Join(' ', Enumerable.Repeat("title", 20));
            var message = string.Join(' ', Enumerable.Repeat("message", 20));
            var (window, card) = ShowToast(new ManualClock(), title, message);

            foreach (var text in new[] { title, message })
            {
                var lines = TextOf(card, text).TextLayout.TextLines;
                Assert.True(lines.Count > 1);
                Assert.DoesNotContain(lines, line => line.HasCollapsed || line.HasOverflowed);
            }

            var scroll = card.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Assert.True(scroll.Extent.Height <= scroll.Viewport.Height);
            window.Close();
        });
    }

    [Fact]
    public async Task A_message_too_tall_for_a_toast_scrolls_and_leaves_the_toast_inside_the_window()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, card) = ShowToast(new ManualClock(), "Failed", string.Join(' ', Enumerable.Repeat("message", 1000)));

            var scroll = card.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.True(LayoutBoundsIn(card, window).Bottom < window.Height);
            window.Close();
        });
    }

    [Fact]
    public async Task The_severity_icon_title_and_close_button_share_the_top_row_above_the_message()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, card) = ShowToast(new ManualClock());
            var icon = BoundsIn(card.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "SeverityIcon"), card);
            var close = BoundsIn(CloseButtonOf(card), card);
            var title = BoundsIn(TextOf(card, "Saved"), card);
            var message = BoundsIn(TextOf(card, "The printer was saved."), card);

            Assert.Equal(title.Center.Y, icon.Center.Y, 1.0);
            Assert.Equal(title.Center.Y, close.Center.Y, 1.0);
            Assert.True(icon.Right <= title.Left);
            Assert.True(title.Right <= close.Left);
            Assert.True(message.Top >= title.Bottom);
            Assert.Equal(icon.Left, message.Left, 1.0);
            window.Close();
        });
    }

    [Fact]
    public async Task The_bar_spans_the_toast_and_covers_its_bottom_edge()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, card) = ShowToast(new ManualClock());
            var bar = BoundsIn(card.GetVisualDescendants().OfType<ProgressBar>().Single(b => b.IsVisible), card);

            Assert.Equal(new Rect(0, card.Bounds.Height - bar.Height, card.Bounds.Width, bar.Height), bar);
            window.Close();
        });
    }

    [Fact]
    public async Task The_close_button_closes_the_toast_when_clicked()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, card) = ShowToast(new ManualClock());
            var center = CenterOf(CloseButtonOf(card), window);

            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);

            Assert.True(card.IsClosing);
            window.Close();
        });
    }

    [Fact]
    public async Task An_error_toast_has_no_countdown_and_stays_until_it_is_closed()
    {
        await HeadlessUi.Run(() =>
        {
            var clock = new ManualClock();
            var (window, notifications) = Attach(clock);
            notifications.ShowError("Failed", "The print could not be started.");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var card = OpenedCardIn(window);

            clock.Advance(TimeSpan.FromHours(1));
            Dispatcher.UIThread.RunJobs();
            Assert.False(card.IsClosing);
            Assert.DoesNotContain(card.GetVisualDescendants().OfType<ProgressBar>(), b => b.IsVisible);
            Assert.True(card.Bounds.Height - BoundsIn(TextOf(card, "The print could not be started."), card).Bottom >= 12);

            var center = CenterOf(CloseButtonOf(card), window);
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            Assert.True(card.IsClosing);
            window.Close();
        });
    }

    [Fact]
    public async Task A_toast_appears_in_the_bottom_right_corner()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, card) = ShowToast(new ManualClock());

            var bounds = LayoutBoundsIn(card, window);
            Assert.InRange(window.Width - bounds.Right, 0, 24);
            Assert.InRange(window.Height - bounds.Bottom, 0, 24);
            window.Close();
        });
    }

    [Fact]
    public async Task A_title_bar_drawn_in_the_window_does_not_push_toasts_over_the_bottom_edge()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, card) = ShowToast(new ManualClock());
            var bottom = LayoutBoundsIn(card, window).Bottom;

            // The headless platform draws no title bar, and only the platform can set its height.
            typeof(Window).GetProperty(nameof(Window.WindowDecorationMargin))!.GetSetMethod(nonPublic: true)!
                .Invoke(window, [new Thickness(0, 30, 0, 0)]);
            window.UpdateLayout();

            Assert.Equal(new Thickness(0, 30, 0, 0), window.WindowDecorationMargin);
            Assert.Equal(bottom, LayoutBoundsIn(card, window).Bottom);
            window.Close();
        });
    }

    [Fact]
    public async Task The_newest_toast_is_in_view_when_the_toasts_do_not_fit_the_window()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, notifications) = Attach(new ManualClock());
            for (var i = 0; i < 5; i++)
            {
                notifications.ShowError($"Failed {i}", string.Join(' ', Enumerable.Repeat("message", 1000)));
            }

            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var newest = LayoutBoundsIn(CardsIn(window).Single(c => ((ToastContent)c.Content!).Title == "Failed 4"), window);
            Assert.True(newest.Top >= 0);
            Assert.True(newest.Bottom <= window.Height);
            window.Close();
        });
    }

    [Fact]
    public async Task A_sixth_message_closes_the_oldest_message_and_never_the_toast_of_a_running_task()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (window, notifications) = Attach(new ManualClock());
            var finish = new TaskCompletionSource();
            var token = CancellationToken.None;
            var running = notifications.RunWithProgressAsync("Saving", null, (_, t) =>
            {
                token = t;
                return finish.Task;
            });
            Dispatcher.UIThread.RunJobs();

            for (var i = 0; i < 6; i++)
            {
                notifications.ShowError($"Failed {i}", "message");
            }

            Dispatcher.UIThread.RunJobs();

            var closing = Assert.Single(CardsIn(window), c => c.IsClosing);
            Assert.Equal("Failed 0", ((ToastContent)closing.Content!).Title);
            Assert.False(token.IsCancellationRequested);

            finish.SetResult();
            await running;
            window.Close();
        });
    }

    [Fact]
    public async Task A_progress_toast_follows_the_work_and_closes_when_it_ends()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (window, notifications) = Attach(new ManualClock());
            var report = new TaskCompletionSource<IProgress<double?>>();
            var finish = new TaskCompletionSource();

            var running = notifications.RunWithProgressAsync("Saving", "report.gcode", async (progress, _) =>
            {
                report.SetResult(progress);
                await finish.Task;
            });
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var card = window.GetVisualDescendants().OfType<NotificationCard>().Single();
            var bar = card.GetVisualDescendants().OfType<ProgressBar>().Single(b => b.IsVisible);
            Assert.True(bar.IsIndeterminate);
            Assert.Equal(1, card.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CardBorder").BorderThickness.Bottom);
            Assert.False(card.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CloseButton").IsVisible);
            Assert.True(card.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Cancel")).IsVisible);
            var cancel = BoundsIn(card.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Cancel")), card);
            Assert.True(cancel.Top >= BoundsIn(TextOf(card, "report.gcode"), card).Bottom);
            Assert.InRange(cancel.Height, 28, 36);
            Assert.Equal(255, ((ISolidColorBrush)card.Background!).Color.A);

            (await report.Task).Report(0.25);
            Dispatcher.UIThread.RunJobs();
            Assert.False(bar.IsIndeterminate);
            Assert.Equal(0.25, bar.Value, 2);

            finish.SetResult();
            await running;
            Dispatcher.UIThread.RunJobs();
            Assert.True(card.IsClosing);
            window.Close();
        });
    }

    [Fact]
    public async Task Cancelling_a_progress_toast_cancels_the_work_and_reaches_the_caller()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (window, notifications) = Attach(new ManualClock());
            var running = notifications.RunWithProgressAsync("Saving", null, (_, token) => Task.Delay(Timeout.Infinite, token));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var cancel = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Cancel"));
            cancel.Command!.Execute(null);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.GetVisualDescendants().OfType<NotificationCard>().Single().IsClosing);
            window.Close();
        });
    }

    private static (Window Window, NotificationService Notifications) Attach(TimeProvider clock)
    {
        var window = new Window { Content = new Border(), Width = 800, Height = 600 };
        window.Show();
        var notifications = new NotificationService(time: clock);
        notifications.Attach(window);
        Dispatcher.UIThread.RunJobs();
        return (window, notifications);
    }

    private static (Window Window, NotificationCard Card) ShowToast(TimeProvider clock, string title = "Saved", string message = "The printer was saved.")
    {
        var window = new Window { Content = new Border(), Width = 800, Height = 600 };
        window.Show();
        var notifications = new NotificationService(time: clock);
        notifications.Attach(window);
        Dispatcher.UIThread.RunJobs();

        notifications.ShowInfo(title, message);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        return (window, OpenedCardIn(window));
    }

    /// <summary>
    /// The only toast, at the place where the layout puts it. The theme's opening animation moves a toast in real time, and
    /// a simulated pointer event renders a frame before it hits, so a click could miss a point measured before that frame.
    /// </summary>
    private static NotificationCard OpenedCardIn(Window window)
    {
        var card = CardsIn(window).Single();
        card.RenderTransform = null;
        window.MouseMove(AwayFromToasts);
        Dispatcher.UIThread.RunJobs();
        return card;
    }

    private static IEnumerable<NotificationCard> CardsIn(Window window) =>
        window.GetVisualDescendants().OfType<NotificationCard>();

    private static TextBlock TextOf(NotificationCard card, string text) =>
        card.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == text);

    private static Button CloseButtonOf(NotificationCard card) =>
        card.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CloseButton");

    private static Rect BoundsIn(Visual visual, Visual relativeTo) =>
        new(visual.TranslatePoint(default, relativeTo) ?? throw new InvalidOperationException("The visual is not in the toast."), visual.Bounds.Size);

    /// <summary>Where the layout puts a visual, whatever its opening animation shows at the moment.</summary>
    private static Rect LayoutBoundsIn(Visual visual, Visual relativeTo) =>
        new(
            visual.GetSelfAndVisualAncestors().TakeWhile(v => v != relativeTo).Aggregate(default(Point), (sum, v) => sum + v.Bounds.Position),
            visual.Bounds.Size);

    private static Point CenterOf(Visual visual, Visual relativeTo) =>
        visual.TranslatePoint(new Point(visual.Bounds.Width / 2, visual.Bounds.Height / 2), relativeTo)
        ?? throw new InvalidOperationException("The toast is not in the window.");

    /// <summary>A clock that moves and fires its timers only when a test advances it.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            _now += by;
            foreach (var timer in _timers.ToList())
            {
                timer.FireIfDue(_now);
            }
        }
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly TimerCallback _callback;
        private readonly ManualClock _clock;
        private readonly object? _state;
        private DateTimeOffset? _dueAt;
        private TimeSpan _period = Timeout.InfiniteTimeSpan;

        public ManualTimer(ManualClock clock, TimerCallback callback, object? state)
        {
            _clock = clock;
            _callback = callback;
            _state = state;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _dueAt = dueTime == Timeout.InfiniteTimeSpan ? null : _clock.GetUtcNow() + dueTime;
            _period = period;
            return true;
        }

        public void FireIfDue(DateTimeOffset now)
        {
            while (_dueAt is { } dueAt && dueAt <= now)
            {
                _dueAt = _period == Timeout.InfiniteTimeSpan ? null : dueAt + _period;
                _callback(_state);
            }
        }

        public void Dispose() => _dueAt = null;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
