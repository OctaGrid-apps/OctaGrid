using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Controls.Dialogs;
using OctaGrid.Client.Dialogs;
using OctaGrid.Client.Models;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>The export and import dialogs with many printers: the list scrolls inside the window and the buttons stay reachable.</summary>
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

    [Fact]
    public async Task The_scroll_area_and_the_buttons_keep_their_place_when_an_export_shows_every_option()
    {
        await HeadlessUi.Run(() =>
        {
            var printers = Enumerable.Range(1, PrinterCount)
                .Select(i => new PrinterListItem(Guid.NewGuid(), $"Printer {i:000}", "octagrid.moonraker", "Moonraker", "10.0.0.1", new Dictionary<string, string>(), [], true, 1))
                .ToList();
            var export = new ExportPrintersViewModel(printers, isExpertMode: true) { IncludeSecrets = true, IncludeActions = true };

            AssertUsable(new ExportPrintersView { DataContext = export }, "Export printers", "Export with secrets");
        });
    }

    [Fact]
    public async Task The_scroll_area_and_the_buttons_keep_their_place_when_an_import_shows_every_note()
    {
        await HeadlessUi.Run(() =>
        {
            var home = new UserPrinterAction(Guid.Empty, "Home", "G28", PrinterActionDanger.Medium, [UniversalPrinterState.Idle]);
            var entries = Enumerable.Range(1, 20)
                .Select(i => new PrinterProfileEntry($"Printer {i:00}", "acme.printer", new Dictionary<string, string>(), new Dictionary<string, string> { ["code"] = "1" }, Actions: [home]))
                .ToList();
            var import = new ImportPrintersViewModel(
                new PrinterProfilesFile(PrinterProfilesFile.FormatName, PrinterProfilesFile.CurrentVersion, DateTimeOffset.UnixEpoch, entries),
                [],
                [new ImportAgentChoice(Guid.NewGuid(), "Office"), new ImportAgentChoice(Guid.NewGuid(), "Garage")],
                _ => [new ConnectorDescriptor("acme.printer", "Acme", "1.0.0", "Acme", ConnectorCapabilities.None, [new SettingField("code", "Code", Secret: true)])],
                isExpertMode: true);

            AssertUsable(new ImportPrintersView { DataContext = import }, "Import printers", "Import");
        });
    }

    // Checks the buttons and the height of the area that scrolls the options and the printers, not which of them is in view.
    private static void AssertUsable(Control view, string header, string confirm)
    {
        var window = new Window { Content = new OverlayDialog { Header = header, Content = view }, Width = 1000, Height = 600 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var list = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => AutomationPropertiesName(s) == "Printers");
        var button = view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, confirm));
        var bottom = button.TranslatePoint(new Point(0, button.Bounds.Height), window)!.Value.Y;
        window.Close();

        Assert.InRange(bottom, 0, 600);
        Assert.True(list.Viewport.Height >= 80, $"The scroll area has only {list.Viewport.Height} of height.");
    }

    private static string? AutomationPropertiesName(Control control) => Avalonia.Automation.AutomationProperties.GetName(control);
}
