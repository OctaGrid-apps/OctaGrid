using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Controls;

[ViewFor(typeof(PrinterDashboardCardViewModel))]
public partial class PrinterDashboardCard : UserControl
{
    public PrinterDashboardCard()
    {
        InitializeComponent();
        TemperatureCarousel.AddHandler(PointerWheelChangedEvent, OnTemperatureWheel, RoutingStrategies.Tunnel);
    }

    // A sideways-only ScrollViewer ignores an ordinary mouse wheel, so the tile row turns it into sideways scrolling, about
    // one tile per notch. At either end, or when every tile fits, the wheel goes on to scroll the dashboard.
    private void OnTemperatureWheel(object? sender, PointerWheelEventArgs e)
    {
        var row = TemperatureCarousel;
        if (e.Delta.Y == 0 || e.Delta.X != 0 || row.Extent.Width <= row.Viewport.Width)
        {
            return;
        }

        var step = this.TryFindResource("Width.TemperatureTile", out var width) && width is double tile ? tile : row.Viewport.Width / 3;
        var x = Math.Clamp(row.Offset.X - e.Delta.Y * step, 0, row.Extent.Width - row.Viewport.Width);
        if (x != row.Offset.X)
        {
            row.Offset = new Vector(x, row.Offset.Y);
            e.Handled = true;
        }
    }
}
