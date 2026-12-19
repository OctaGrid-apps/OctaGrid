using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Dialogs;

[ViewFor(typeof(ManageDashboardsViewModel))]
public partial class ManageDashboardsView : UserControl
{
    public ManageDashboardsView()
    {
        InitializeComponent();
    }

    private void OnNameBoxLoaded(object? sender, RoutedEventArgs e) => StartNaming(sender);

    private void OnNameBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty)
        {
            // The box cannot take the focus until the row around it is visible too.
            Dispatcher.UIThread.Post(() => StartNaming(sender));
        }
    }

    private static void StartNaming(object? sender)
    {
        if (sender is TextBox { IsEffectivelyVisible: true } box)
        {
            box.Focus();
            box.SelectAll();
        }
    }
}
