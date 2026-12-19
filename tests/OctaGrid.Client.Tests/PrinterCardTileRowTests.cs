using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Controls;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Tests;

/// <summary>The card's temperature tiles: they fill its width, and a printer with more than fit scrolls them sideways.</summary>
[Collection(UiCollection.Name)]
public class PrinterCardTileRowTests
{
    private static (Window Window, ScrollViewer Row, IReadOnlyList<TemperatureTile> Tiles) Show(int nozzles, int? active = null)
    {
        var item = new PrinterStatusWidget { Id = Guid.NewGuid(), Name = "Toolchanger", State = UniversalPrinterState.Idle };
        item.ShowTemperatures(MainTemperatures.Of(new PrinterTelemetry(item.Id)
        {
            Tools = [.. Enumerable.Range(0, nozzles).Select(i => new PrinterTool($"t{i}", i) { IsActive = i == active })],
            Temperatures =
            [
                .. Enumerable.Range(0, nozzles).Select(i => new TemperatureSensor($"n{i}", TemperatureRole.Nozzle, 30) { ToolId = $"t{i}" }),
                new TemperatureSensor(TemperatureSensorIds.Bed, TemperatureRole.Bed, 60),
            ],
        }));
        var card = new PrinterDashboardCardViewModel(item, new DesignPrinterCommandsClient(), new ByteArrayImageCache());
        var control = new PrinterDashboardCard { DataContext = card };
        var window = new Window { Content = control, Width = 400, Height = 500 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var row = control.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "TemperatureCarousel");
        return (window, row, row.GetVisualDescendants().OfType<TemperatureTile>().ToList());
    }

    [Fact]
    public async Task A_hotend_and_bed_share_the_card_width_without_scrolling()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, row, tiles) = Show(nozzles: 1);

            Assert.Equal(2, tiles.Count);
            Assert.Equal(row.Viewport.Width, row.Extent.Width, precision: 0);
            Assert.True(tiles[0].Bounds.Width > row.Viewport.Width / 3, $"tile is {tiles[0].Bounds.Width} of {row.Viewport.Width}");
            window.Close();
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Two_hotends_and_a_bed_fit_without_scrolling_whichever_is_active(int active)
    {
        await HeadlessUi.Run(() =>
        {
            var (window, row, tiles) = Show(nozzles: 2, active);

            Assert.Equal(3, tiles.Count);
            Assert.True(row.Extent.Width <= row.Viewport.Width, $"extent {row.Extent.Width}, viewport {row.Viewport.Width}");
            Assert.All(tiles, t => Assert.Equal(tiles[0].Bounds.Width, t.Bounds.Width, precision: 0));
            window.Close();
        });
    }

    [Fact]
    public async Task More_tiles_than_fit_scroll_sideways_and_none_gets_narrower_than_a_tile()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, row, tiles) = Show(nozzles: 5);

            Assert.Equal(6, tiles.Count);
            Assert.True(row.Extent.Width > row.Viewport.Width, $"extent {row.Extent.Width}, viewport {row.Viewport.Width}");
            var narrowest = (double)Application.Current!.FindResource("Width.TemperatureTile")!;
            Assert.All(tiles, t => Assert.True(t.Bounds.Width >= narrowest, $"tile is {t.Bounds.Width}"));

            window.MouseWheel(row.TranslatePoint(new Point(20, 20), window)!.Value, new Vector(0, -1));
            Dispatcher.UIThread.RunJobs();

            Assert.True(row.Offset.X > 0, "the mouse wheel scrolls the row");
            window.Close();
        });
    }
}
