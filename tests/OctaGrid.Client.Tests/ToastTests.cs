using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Headless;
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

        public ManualTimer(ManualClock clock, TimerCallback callback, object? state)
        {
            _clock = clock;
            _callback = callback;
            _state = state;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _dueAt = dueTime == Timeout.InfiniteTimeSpan ? null : _clock.GetUtcNow() + dueTime;
            return true;
        }

        public void FireIfDue(DateTimeOffset now)
        {
            if (_dueAt is { } dueAt && dueAt <= now)
            {
                _dueAt = null;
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
