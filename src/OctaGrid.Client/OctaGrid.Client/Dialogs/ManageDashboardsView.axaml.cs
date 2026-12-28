using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using OctaGrid.Client.Controls.Dialogs;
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

    // Not a KeyBinding: those run before the key event, so a repeat that the dialog ignores would still save.
    private void OnNameBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None }
            && sender is TextBox { DataContext: DashboardItemViewModel item }
            && item.SaveCommand.CanExecute(null))
        {
            e.Handled = true;
            item.SaveCommand.Execute(null);
        }
    }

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
            // Enter on the Rename button opens the box, and its repeats would save the name.
            if (TopLevel.GetTopLevel(box) is { } topLevel)
            {
                OverlayDialog.IgnoreHeldKeys(topLevel);
            }

            box.Focus();
            box.SelectAll();
        }
    }
}
