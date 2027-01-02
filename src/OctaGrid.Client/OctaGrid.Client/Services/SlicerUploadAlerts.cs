using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Models;

namespace OctaGrid.Client.Services;

/// <summary>
/// Brings what happens in the slicer inbox and receiver to the UI thread, and tells the user that a file arrived: with
/// a Windows notification while the window is hidden or minimized, because the user is in the slicer then.
/// </summary>
public sealed class SlicerUploadAlerts
{
    private readonly INotificationService _notifications;
    private readonly ApplicationState _state;
    private readonly ISystemNotifications _systemNotifications;

    public SlicerUploadAlerts(
        INotificationService notifications,
        ApplicationState state,
        ISystemNotifications? systemNotifications = null,
        ISlicerInbox? inbox = null,
        ISlicerReceiver? receiver = null)
    {
        _notifications = notifications;
        _state = state;
        _systemNotifications = systemNotifications ?? new NullSystemNotifications();
        if (inbox is not null)
        {
            inbox.Changed += (_, _) => Dispatcher.UIThread.Post(() => WeakReferenceMessenger.Default.Send(new SlicerInboxChanged()));
            inbox.Received += (_, file) => Dispatcher.UIThread.Post(() => Announce(file));
        }

        if (receiver is not null)
        {
            receiver.StatusChanged += (_, _) => Dispatcher.UIThread.Post(() => WeakReferenceMessenger.Default.Send(new SlicerReceiverChanged()));
        }
    }

    internal void Announce(SlicerFile file)
    {
        const string Title = "File received";
        var message = $"{file.Name} is waiting in the Library.";
        if (_state.IsInBackground)
        {
            _systemNotifications.Show(Title, message);
        }
        else
        {
            _notifications.ShowInfo(Title, message);
        }
    }
}
