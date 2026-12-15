using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Controls.Dialogs;
using OctaGrid.Client.Dialogs;
using OctaGrid.Client.Models;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Tests;

/// <summary>The export dialog with many printers: the list scrolls inside the window and its buttons stay reachable.</summary>
[Collection(UiCollection.Name)]
public class PrinterExportDialogTests
{
    private const int PrinterCount = 150;

    [Fact]
    public async Task A_long_printer_list_scrolls_and_keeps_the_buttons_in_the_window()
    {
        await HeadlessUi.Run(() =>
        {
            var printers = Enumerable.Range(1, PrinterCount)
                .Select(i => new PrinterListItem(Guid.NewGuid(), $"Printer {i:000}", "octagrid.moonraker", "Moonraker", "10.0.0.1", new Dictionary<string, string>(), [], true, 1))
                .ToList();
            var view = new ExportPrintersView { DataContext = new ExportPrintersViewModel(printers) };
            var window = new Window { Content = new OverlayDialog { Header = "Export printers", Content = view }, Width = 1000, Height = 600 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var list = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => AutomationPropertiesName(s) == "Printers");
            Assert.True(list.Extent.Height > list.Viewport.Height, "The list should be taller than the space it has, and scroll.");

            var export = view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Export"));
            var bottom = export.TranslatePoint(new Point(0, export.Bounds.Height), window)!.Value.Y;
            Assert.InRange(bottom, 0, window.Height);

            var rows = view.GetVisualDescendants().OfType<ItemsControl>().Single(i => i.ItemsSource is IReadOnlyList<ExportPrinterChoice>);
            Assert.InRange(rows.GetRealizedContainers().Count(), 1, 40);
            window.Close();
        });
    }

    private static string? AutomationPropertiesName(Control control) => Avalonia.Automation.AutomationProperties.GetName(control);
}
