using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Controls;

/// <summary>The Places view of the dashboard.</summary>
public partial class PlacesPanel : UserControl
{
    public PlacesPanel()
    {
        InitializeComponent();
    }

    private PlacesViewModel? ViewModel => DataContext as PlacesViewModel;

    // Not a KeyBinding: those run before the key event, so an Esc still held from closing a dialog would act here too.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && ViewModel is { } viewModel)
        {
            FocusPosition(viewModel.Picked ?? OpenPosition());
            viewModel.BackCommand.Execute(null);
            e.Handled = true;
        }
    }

    // These buttons hide themselves, which would lose the focus. Click is raised before the command runs.
    private void OnMoveButtonClick(object? sender, RoutedEventArgs e) => FocusPosition(ViewModel?.Picked);

    private void OnCloseCardClick(object? sender, RoutedEventArgs e) => FocusPosition(OpenPosition());

    private PlacePositionViewModel? OpenPosition() => ViewModel is { OpenCard: { } card } viewModel
        ? viewModel.AllPositions().FirstOrDefault(p => p.Tile?.Card == card)
        : null;

    private void FocusPosition(PlacePositionViewModel? position)
    {
        if (position is not null)
        {
            this.GetVisualDescendants().OfType<PlacePositionTile>().FirstOrDefault(t => t.DataContext == position)?.FocusButton();
        }
    }
}
