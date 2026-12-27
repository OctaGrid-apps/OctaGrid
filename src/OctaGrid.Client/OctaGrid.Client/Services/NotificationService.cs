using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace OctaGrid.Client.Services;

public class NotificationService : INotificationService
{
    private static readonly TimeSpan DisplayTime = TimeSpan.FromSeconds(5);

    private const int MaxMessages = 5;

    private static readonly TimeSpan CountdownStep = TimeSpan.FromMilliseconds(50);

    private readonly ILogger<NotificationService> _logger;

    private readonly TimeProvider _time;

    private readonly ConcurrentDictionary<object, ToastContent> _tracked = new();

    private Action? _detach;

    // WindowNotificationManager needs a live TopLevel, which doesn't exist when the container is built.
    // The first view that has one calls Attach; until then notifications are dropped.
    private WindowNotificationManager? _manager;

    private TopLevel? _topLevel;

    public NotificationService(ILogger<NotificationService>? logger = null, TimeProvider? time = null)
    {
        _logger = logger ?? NullLogger<NotificationService>.Instance;
        _time = time ?? TimeProvider.System;
    }

    public void Attach(TopLevel topLevel)
    {
        if (ReferenceEquals(_topLevel, topLevel))
        {
            return;
        }

        // A new window replaces the old one, so toasts follow the window the user is looking at.
        _detach?.Invoke();
        _detach = null;
        _topLevel = topLevel;

        // The default manager lives in the adorner layer, which is drawn below the overlay layer that hosts
        // dialogs, so a toast raised from a dialog would be hidden behind it. Host it in the overlay layer instead.
        var overlayLayer = OverlayLayer.GetOverlayLayer(topLevel);
        if (overlayLayer is null)
        {
            _manager = new WindowNotificationManager(topLevel) { Position = NotificationPosition.BottomRight, MaxItems = int.MaxValue };
            _logger.LogDebug("WindowNotificationManager attached to TopLevel");
            return;
        }

        // No background and no hit testing of its own: only the toasts take input, the page below keeps working.
        var manager = new WindowNotificationManager { Position = NotificationPosition.BottomRight, MaxItems = int.MaxValue, ZIndex = int.MaxValue, Background = null };

        // The overlay layer is a Canvas: it does not stretch its children, so follow the window size by hand.
        // A title bar drawn in the client area covers the top of the overlay layer, with the window's buttons in it.
        // TODO(BeardVis): confirm WindowDecorationMargin is the title bar's height under the drawn title bar on Windows and zero with system decorations (Linux) and without a Window (WASM).
        void FillBelowTitleBar()
        {
            var top = topLevel is Window window ? window.WindowDecorationMargin.Top : 0;
            manager.Margin = new Thickness(0, top, 0, 0);
            manager.Width = topLevel.Bounds.Width;
            manager.Height = Math.Max(0, topLevel.Bounds.Height - top);
        }

        void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.BoundsProperty || e.Property == Window.WindowDecorationMarginProperty)
            {
                FillBelowTitleBar();
            }
        }

        topLevel.PropertyChanged += OnPropertyChanged;
        FillBelowTitleBar();

        overlayLayer.Children.Add(manager);
        _manager = manager;
        _detach = () =>
        {
            topLevel.PropertyChanged -= OnPropertyChanged;
            overlayLayer.Children.Remove(manager);
        };
        _logger.LogDebug("WindowNotificationManager attached to the overlay layer");
    }

    public void ShowError(string title, string message) => Show(title, message, NotificationType.Error);

    public void ShowInfo(string title, string message) => Show(title, message, NotificationType.Information);

    public void ShowSuccess(string title, string message) => Show(title, message, NotificationType.Success);

    public void ShowWarning(string title, string message) => Show(title, message, NotificationType.Warning);

    public async Task RunWithProgressAsync(string title, string? message, Func<IProgress<double?>, CancellationToken, Task> work, object? subject = null, CancellationToken cancellationToken = default)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var content = new ToastContent(title, message, NotificationType.Information)
        {
            IsTracking = true,
            IsIndeterminate = true,
            CancelCommand = new RelayCommand(cancellation.Cancel),
        };

        if (subject is not null)
        {
            _tracked[subject] = content;
        }

        var card = _manager is null ? null : await Dispatcher.UIThread.InvokeAsync(() => ShowCard(content, displayTime: null));
        if (card is null)
        {
            _logger.LogDebug("Progress notification '{Title}' is not shown: WindowNotificationManager is not attached yet", title);
        }

        var finished = false;

        // Closing the toast stops the task: a task that goes on with nothing to show it would be lost to the user.
        void OnClosed(object? sender, RoutedEventArgs e)
        {
            if (!finished)
            {
                cancellation.Cancel();
            }
        }

        card?.NotificationClosed += OnClosed;
        try
        {
            await work(new ToastProgress(content), cancellation.Token);
        }
        finally
        {
            finished = true;
            if (subject is not null)
            {
                _tracked.TryRemove(new KeyValuePair<object, ToastContent>(subject, content));
            }

            Dispatcher.UIThread.Post(() => content.IsFinished = true);
            if (card is not null)
            {
                card.NotificationClosed -= OnClosed;
                Dispatcher.UIThread.Post(card.Close);
            }
        }
    }

    public ToastContent? FindProgress(object subject) => _tracked.GetValueOrDefault(subject);

    private void Show(string title, string message, NotificationType type)
    {
        if (_manager is null)
        {
            _logger.LogWarning("Dropped {NotificationType} notification '{Title}': WindowNotificationManager is not attached yet", type, title);
            return;
        }

        // An error waits for the user: one that closes by itself is lost to whoever was not looking.
        var closesByItself = type != NotificationType.Error;
        Dispatcher.UIThread.Post(() => ShowCard(
            new ToastContent(title, message, type) { IsCountingDown = closesByItself, Fraction = 1 },
            closesByItself ? DisplayTime : null));
    }

    // The manager closes a toast on a timer that cannot be paused, so the toast is shown without an expiry and
    // DismissTimer closes it instead, holding its time while the pointer is over it.
    private NotificationCard? ShowCard(ToastContent content, TimeSpan? displayTime)
    {
        if (_manager is not { } manager)
        {
            return null;
        }

        manager.Show(content, content.Type, TimeSpan.Zero);
        CloseOldestMessage(manager);

        // Before the manager's template is applied its toasts are never shown, so there is no card to time.
        var card = manager.GetVisualDescendants().OfType<NotificationCard>().FirstOrDefault(c => ReferenceEquals(c.Content, content));
        card?.Classes.Add("toast");
        if (card is not null && content.IsTracking)
        {
            card.Classes.Add("progress");
        }

        if (card is not null && displayTime is { } time)
        {
            DismissTimer.Start(card, content, time, _time);
        }

        return card;
    }

    // The manager's own MaxItems also counts the toasts of running tasks, and closing one of those cancels its task.
    private static void CloseOldestMessage(WindowNotificationManager manager)
    {
        var messages = manager.GetVisualDescendants().OfType<NotificationCard>()
            .Where(c => !c.IsClosing && c.Content is ToastContent { IsTracking: false })
            .ToList();
        if (messages.Count > MaxMessages)
        {
            messages[0].Close();
        }
    }

    private sealed class ToastProgress : IProgress<double?>
    {
        private readonly ToastContent _content;

        public ToastProgress(ToastContent content)
        {
            _content = content;
        }

        public void Report(double? value) => Dispatcher.UIThread.Post(() => _content.Report(value));
    }

    /// <summary>Closes a toast once it has been shown for its display time without the pointer over it.</summary>
    private sealed class DismissTimer
    {
        private readonly NotificationCard _card;

        private readonly ToastContent _content;

        private readonly TimeSpan _displayTime;

        private readonly TimeProvider _time;

        private DateTimeOffset _dueAt;

        private TimeSpan _remaining;

        private ITimer? _timer;

        private ITimer? _ticker;

        private DismissTimer(NotificationCard card, ToastContent content, TimeSpan displayTime, TimeProvider time)
        {
            _card = card;
            _content = content;
            _displayTime = displayTime;
            _time = time;
            _remaining = displayTime;
        }

        public static void Start(NotificationCard card, ToastContent content, TimeSpan displayTime, TimeProvider time)
        {
            var dismissTimer = new DismissTimer(card, content, displayTime, time);
            card.PropertyChanged += dismissTimer.OnCardPropertyChanged;
            card.NotificationClosed += dismissTimer.OnCardClosed;
            dismissTimer.Run();
        }

        private void Run()
        {
            _dueAt = _time.GetUtcNow() + _remaining;
            ITimer? timer = null;
            timer = _time.CreateTimer(_ => Dispatcher.UIThread.Post(() => OnDue(timer)), null, _remaining, Timeout.InfiniteTimeSpan);
            _timer = timer;
            _ticker = _time.CreateTimer(_ => Dispatcher.UIThread.Post(ShowTimeLeft), null, CountdownStep, CountdownStep);
        }

        private void Pause()
        {
            if (_timer is null)
            {
                return;
            }

            _timer.Dispose();
            _timer = null;
            _ticker?.Dispose();
            _ticker = null;
            var left = _dueAt - _time.GetUtcNow();
            _remaining = left > TimeSpan.Zero ? left : TimeSpan.Zero;
            ShowTimeLeft();
        }

        private void ShowTimeLeft()
        {
            var left = _timer is null ? _remaining : _dueAt - _time.GetUtcNow();
            _content.Fraction = Math.Clamp(left / _displayTime, 0, 1);
        }

        // A timer that was paused or replaced may still have posted its callback, so only the current one closes the toast.
        private void OnDue(ITimer? timer)
        {
            if (timer is null || !ReferenceEquals(timer, _timer))
            {
                return;
            }

            Stop();
            _card.Close();
        }

        private void OnCardPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != InputElement.IsPointerOverProperty)
            {
                return;
            }

            if (_card.IsPointerOver)
            {
                Pause();
            }
            else if (_timer is null)
            {
                Run();
            }
        }

        private void OnCardClosed(object? sender, RoutedEventArgs e) => Stop();

        private void Stop()
        {
            _timer?.Dispose();
            _timer = null;
            _ticker?.Dispose();
            _ticker = null;
            _card.PropertyChanged -= OnCardPropertyChanged;
            _card.NotificationClosed -= OnCardClosed;
        }
    }
}
