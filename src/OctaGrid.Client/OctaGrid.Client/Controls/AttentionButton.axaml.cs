using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Controls.Dialogs;

namespace OctaGrid.Client.Controls;

/// <summary>Counts and lists the printers that wait for someone while the user hides the <see cref="AttentionStrip"/>.</summary>
public partial class AttentionButton : UserControl
{
    public AttentionButton()
    {
        InitializeComponent();
    }

    // Click is raised before the command runs, and closing the list takes the command away from the button.
    private void OnListClick(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() => ShowButton.Flyout?.Hide());

    // This button goes away with the command; the focus moves to the one that brings it back.
    private void OnShowAsPanelClick(object? sender, RoutedEventArgs e)
    {
        var page = this.FindAncestorOfType<ContentPage>();
        if (TopLevel.GetTopLevel(this) is { } window)
        {
            OverlayDialog.IgnoreHeldKeys(window);
        }

        Dispatcher.UIThread.Post(() =>
        {
            ShowButton.Flyout?.Hide();
            page?.FindDescendantOfType<AttentionStrip>()?.HideButton.Focus();
        });
    }
}
