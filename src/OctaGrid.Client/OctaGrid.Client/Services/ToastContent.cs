using Avalonia.Controls.Notifications;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace OctaGrid.Client.Services;

/// <summary>What a toast shows: its text, and a countdown to its closing, the progress of a task, or neither when it waits for the user.</summary>
public sealed partial class ToastContent : ObservableObject
{
    public ToastContent(string title, string? message, NotificationType type)
    {
        Title = title;
        Message = message;
        Type = type;
    }

    public string? Title { get; }

    public string? Message { get; }

    public NotificationType Type { get; }

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    /// <summary>The share of the time left (countdown) or of the work done (progress), from 0 to 1.</summary>
    [ObservableProperty]
    public partial double Fraction { get; set; }

    /// <summary>The task has no known size, so its bar only shows that it is running.</summary>
    [ObservableProperty]
    public partial bool IsIndeterminate { get; set; }

    /// <summary>The toast closes by itself, and its bar shows the time left.</summary>
    [ObservableProperty]
    public partial bool IsCountingDown { get; set; }

    /// <summary>The toast stays while a task runs, and its bar shows how far the task is.</summary>
    [ObservableProperty]
    public partial bool IsTracking { get; set; }

    /// <summary>The task has ended, however it ended.</summary>
    [ObservableProperty]
    public partial bool IsFinished { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCancellable))]
    public partial IRelayCommand? CancelCommand { get; set; }

    public bool IsCancellable => CancelCommand is not null;

    /// <summary>Sets the progress of the task: a share from 0 to 1, or <see langword="null"/> when it cannot be told.</summary>
    public void Report(double? value)
    {
        IsIndeterminate = value is null;
        Fraction = value is { } share ? Math.Clamp(share, 0, 1) : 0;
    }
}
