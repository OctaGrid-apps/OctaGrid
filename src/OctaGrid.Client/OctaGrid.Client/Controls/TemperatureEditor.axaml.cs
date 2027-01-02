using Avalonia.Controls;
using Avalonia.Interactivity;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Controls;

/// <summary>The content of a temperature tile's flyout: sets the heater's target or turns it off.</summary>
public partial class TemperatureEditor : UserControl
{
    public TemperatureEditor()
    {
        InitializeComponent();
    }

    /// <summary>Opens the editor of the tile's heater in a flyout at the button. It closes once the printer took a target.</summary>
    public static void Show(Button button, TemperatureTileViewModel tile, PrinterTemperatureViewModel temperature)
    {
        temperature.Edit(tile);
        var flyout = new Flyout
        {
            Content = new TemperatureEditor { DataContext = temperature },
            Placement = PlacementMode.BottomEdgeAlignedLeft,
        };
        void Hide(object? sender, EventArgs e) => flyout.Hide();
        temperature.Accepted += Hide;
        flyout.Closed += (_, _) =>
        {
            temperature.Accepted -= Hide;
            if (temperature.Tile == tile)
            {
                temperature.Close();
            }
        };
        flyout.ShowAt(button);
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        InputBox.Focus();
        InputBox.SelectAll();
    }
}
