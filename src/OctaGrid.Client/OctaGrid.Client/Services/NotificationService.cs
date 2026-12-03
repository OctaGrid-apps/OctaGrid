using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace OctaGrid.Client.Services;

public class NotificationService : INotificationService
{
    private static readonly TimeSpan DisplayTime = TimeSpan.FromSeconds(5);

    private readonly ILogger<NotificationService> _logger;

    private readonly TimeProvider _time;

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
            _manager = new WindowNotificationManager(topLevel) { Position = NotificationPosition.TopRight };
            _logger.LogDebug("WindowNotificationManager attached to TopLevel");
            return;
        }

        // No background and no hit testing of its own: only the toasts take input, the page below keeps working.
        var manager = new WindowNotificationManager { Position = NotificationPosition.TopRight, ZIndex = int.MaxValue, Background = null };

        // The overlay layer is a Canvas: it does not stretch its children, so follow the window size by hand.
        void Resize()
        {
            manager.Width = topLevel.Bounds.Width;
            manager.Height = topLevel.Bounds.Height;
        }

        void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.BoundsProperty)
            {
                Resize();
            }
        }

        topLevel.PropertyChanged += OnPropertyChanged;
        Resize();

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

    private void Show(string title, string message, NotificationType type)
    {
        if (_manager is null)
        {
            _logger.LogWarning("Dropped {NotificationType} notification '{Title}': WindowNotificationManager is not attached yet", type, title);
            return;
        }

        Dispatcher.UIThread.Post(() => ShowOnUiThread(title, message, type));
    }

    private void ShowOnUiThread(string title, string message, NotificationType type)
    {
        if (_manager is not { } manager)
        {
            return;
        }

        // The manager closes a toast on a timer that cannot be paused, so the toast is shown without an expiry and
        // DismissTimer closes it instead, holding its time while the pointer is over it.
        var notification = new Notification(title, message, type, TimeSpan.Zero);
        manager.Show(notification);

        // Before the manager's template is applied its toasts are never shown, so there is no card to time.
        var card = manager.GetVisualDescendants().OfType<NotificationCard>().FirstOrDefault(c => ReferenceEquals(c.Content, notification));
        if (card is not null)
        {
            DismissTimer.Start(card, DisplayTime, _time);
        }
    }

    /// <summary>Closes a toast once it has been shown for its display time without the pointer over it.</summary>
    private sealed class DismissTimer
    {
        private readonly NotificationCard _card;

        private readonly TimeProvider _time;

        private DateTimeOffset _dueAt;

        private TimeSpan _remaining;

        private ITimer? _timer;

        private DismissTimer(NotificationCard card, TimeSpan displayTime, TimeProvider time)
        {
            _card = card;
            _time = time;
            _remaining = displayTime;
        }

        public static void Start(NotificationCard card, TimeSpan displayTime, TimeProvider time)
        {
            var dismissTimer = new DismissTimer(card, displayTime, time);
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
        }

        private void Pause()
        {
            if (_timer is null)
            {
                return;
            }

            _timer.Dispose();
            _timer = null;
            var left = _dueAt - _time.GetUtcNow();
            _remaining = left > TimeSpan.Zero ? left : TimeSpan.Zero;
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
            _card.PropertyChanged -= OnCardPropertyChanged;
            _card.NotificationClosed -= OnCardClosed;
        }
    }
}
