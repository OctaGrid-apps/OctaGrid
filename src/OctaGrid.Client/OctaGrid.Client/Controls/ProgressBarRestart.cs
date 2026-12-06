using Avalonia;
using Avalonia.Controls;

namespace OctaGrid.Client.Controls;

/// <summary>
/// An indeterminate bar that was shown while its page was away stays frozen when the page comes back;
/// turning the animation off and on again starts it.
/// </summary>
public static partial class ProgressBarRestart
{
    static ProgressBarRestart()
    {
        RestartsWhenAttachedProperty.Changed.AddClassHandler<ProgressBar>(RestartsWhenAttachedChanged);
    }

    /// <summary>Whether the bar restarts its animation each time it is attached to the visual tree.</summary>
    [GeneratedAttachedProperty]
    public static partial bool GetRestartsWhenAttached(ProgressBar element);

    private static void RestartsWhenAttachedChanged(ProgressBar bar, AvaloniaPropertyChangedEventArgs e)
    {
        bar.AttachedToVisualTree -= OnBarAttached;
        if (e.GetNewValue<bool>())
        {
            bar.AttachedToVisualTree += OnBarAttached;
        }
    }

    private static void OnBarAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is ProgressBar { IsIndeterminate: true } bar)
        {
            // Deliberately set twice: assigning true to a bar that is already true does not restart it.
            bar.IsIndeterminate = false;
            bar.IsIndeterminate = true;
        }
    }
}
