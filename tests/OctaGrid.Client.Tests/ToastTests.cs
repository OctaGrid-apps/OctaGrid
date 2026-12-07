using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Headless;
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
    public async Task A_progress_toast_follows_the_work_and_closes_when_it_ends()
    {
        await HeadlessUi.Run(async () =>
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
            Assert.False(card.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CloseButton").IsVisible);
            Assert.True(card.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Cancel")).IsVisible);
            Assert.True(((ISolidColorBrush)card.Background!).Color.A == 255);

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
        await HeadlessUi.Run(async () =>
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

    private static (Window Window, NotificationCard Card) ShowToast(TimeProvider clock)
    {
        var window = new Window { Content = new Border(), Width = 800, Height = 600 };
        window.Show();
        var notifications = new NotificationService(time: clock);
        notifications.Attach(window);
        Dispatcher.UIThread.RunJobs();

        notifications.ShowInfo("Saved", "The printer was saved.");
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var card = window.GetVisualDescendants().OfType<NotificationCard>().Single();
        window.MouseMove(AwayFromToasts);
        Dispatcher.UIThread.RunJobs();
        return (window, card);
    }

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
