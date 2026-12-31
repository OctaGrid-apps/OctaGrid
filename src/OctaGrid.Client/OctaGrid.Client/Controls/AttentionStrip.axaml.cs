using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Controls;

/// <summary>
/// The printers that wait for someone. It belongs below the printers and has a fixed height: otherwise it would move them
/// when what it shows changes, and a click meant for one printer could stop another.
/// </summary>
public partial class AttentionStrip : UserControl
{
    public AttentionStrip()
    {
        InitializeComponent();
        Row.SizeChanged += (_, _) => UpdateCapacity();
        DataContextChanged += (_, _) => UpdateCapacity();
    }

    // Click is raised before the command runs, and closing the list takes the command away from the button.
    private void OnListClick(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() => ShowAllButton.Flyout?.Hide());

    private void UpdateCapacity()
    {
        if (DataContext is AttentionViewModel viewModel
            && Row.Bounds.Width > 0
            && this.TryFindResource("Width.AttentionItem", out var width)
            && this.TryFindResource("Gap.Inline", out var gap))
        {
            viewModel.Capacity = Math.Max(1, (int)((Row.Bounds.Width + (double)gap!) / ((double)width! + (double)gap!)));
        }
    }
}
