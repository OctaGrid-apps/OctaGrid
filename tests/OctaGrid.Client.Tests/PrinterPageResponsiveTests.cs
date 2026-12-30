using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Tests;

/// <summary>The printer page at different widths: it follows its own width, not a fixed number of columns.</summary>
[Collection(UiCollection.Name)]
public class PrinterPageResponsiveTests
{
    private static (Window Window, PrinterPageView View, PrinterPageViewModel Page) Show(double width)
    {
        var page = DesignData.PrinterPage;
        var view = new PrinterPageView { DataContext = page };
        var window = new Window { Content = view, Width = width, Height = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, view, page);
    }

    private static T Named<T>(Control root, string name)
        where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Resize(Window window, double width)
    {
        window.Width = width;
        Dispatcher.UIThread.RunJobs();
    }

    private sealed record Cards(
        Border Job, Border Camera, Border Motion, Border Temperatures, Border Filament, Border Actions, Border History)
    {
        public Border[] All => [Job, Camera, Motion, Temperatures, Filament, Actions, History];
    }

    // Every card is shown: which of them a printer has is not what these tests are about.
    private static Cards ShowAll(Control view)
    {
        Border Card(string name) => Named<Border>(view, name);
        var cards = new Cards(
            Card("JobCard"), Card("CameraCard"), Card("MotionCard"), Card("TemperaturesCard"),
            Card("FilamentCard"), Card("ActionsCard"), Card("HistoryCard"));
        foreach (var card in cards.All)
        {
            card.IsVisible = true;
        }

        Dispatcher.UIThread.RunJobs();
        return cards;
    }

    private static void AssertRow(double width, params Border[] row)
    {
        Assert.All(row, card => Assert.Equal((row[0].Bounds.Y, row[0].Bounds.Height), (card.Bounds.Y, card.Bounds.Height)));
        Assert.Equal(0, row[0].Bounds.X);
        for (var i = 1; i < row.Length; i++)
        {
            Assert.True(row[i].Bounds.X > row[i - 1].Bounds.Right, $"{row[i].Name} is not right of {row[i - 1].Name}");
        }

        Assert.Equal(width, row[^1].Bounds.Right, 1);
    }

    private static void AssertRowsInOrder(double width, params Border[][] rows)
    {
        for (var i = 0; i < rows.Length; i++)
        {
            AssertRow(width, rows[i]);
            if (i > 0)
            {
                Assert.True(rows[i][0].Bounds.Y > rows[i - 1][0].Bounds.Bottom, $"{rows[i][0].Name} is not below the row before");
            }
        }
    }

    private static double PanelWidth(Control view) => Named<Panel>(view, "OverviewCards").Bounds.Width;

    [Fact]
    public async Task A_very_wide_page_shows_the_cards_in_rows_of_three_columns()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, view, _) = Show(1600);
            var c = ShowAll(view);

            AssertRowsInOrder(PanelWidth(view), [c.Job, c.Camera, c.Motion], [c.Temperatures], [c.Filament, c.Actions], [c.History]);
            Assert.Equal(c.Camera.Bounds.Right, c.Filament.Bounds.Right, 1);
            Assert.Equal(c.Motion.Bounds.X, c.Actions.Bounds.X, 1);
            window.Close();
        });
    }

    [Fact]
    public async Task A_wide_page_shows_the_cards_in_rows_of_two_columns()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, view, _) = Show(1100);
            var c = ShowAll(view);

            AssertRowsInOrder(
                PanelWidth(view), [c.Job, c.Camera], [c.Temperatures], [c.Motion, c.Actions], [c.Filament], [c.History]);
            window.Close();
        });
    }

    [Fact]
    public async Task A_narrow_page_stacks_the_cards_at_the_full_width()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, view, _) = Show(1600);
            var c = ShowAll(view);

            Resize(window, 600);

            AssertRowsInOrder(
                PanelWidth(view),
                [c.Job], [c.Temperatures], [c.Camera], [c.Motion], [c.Filament], [c.Actions], [c.History]);
            window.Close();
        });
    }

    [Fact]
    public async Task The_columns_come_back_when_the_page_is_widened_again()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, view, _) = Show(600);
            var c = ShowAll(view);

            Resize(window, 1600);

            AssertRow(PanelWidth(view), c.Job, c.Camera, c.Motion);
            window.Close();
        });
    }

    [Fact]
    public async Task The_other_cards_of_a_row_take_the_room_of_a_hidden_one()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, view, _) = Show(1600);
            var c = ShowAll(view);

            c.Camera.IsVisible = false;
            c.Filament.IsVisible = false;
            Dispatcher.UIThread.RunJobs();

            AssertRowsInOrder(PanelWidth(view), [c.Job, c.Motion], [c.Temperatures], [c.Actions], [c.History]);
            Assert.Equal(c.Job.Bounds.Width, c.Motion.Bounds.Width, 1);
            window.Close();
        });
    }

    // Widths where a column is not a whole number of pixels.
    [Theory]
    [InlineData(1003)]
    [InlineData(1302)]
    [InlineData(1920)]
    public async Task No_card_reaches_past_the_panel_when_the_columns_do_not_divide_evenly(double width)
    {
        await HeadlessUi.Run(() =>
        {
            var (window, view, _) = Show(width);
            var cards = ShowAll(view);

            Assert.All(cards.All, card => Assert.True(card.Bounds.Right <= PanelWidth(view), $"{card.Name} ends at {card.Bounds.Right}"));
            window.Close();
        });
    }

    [Theory]
    [InlineData(1600)]
    [InlineData(781)]
    public async Task A_long_actions_error_wraps_and_leaves_its_retry_button_inside_the_card(double width)
    {
        await HeadlessUi.Run(() =>
        {
            var (window, view, page) = Show(width);
            var card = ShowAll(view).Actions;

            // Only a failed read sets the message; the layout is what is under test.
            typeof(PrinterActionsViewModel).GetProperty(nameof(PrinterActionsViewModel.LoadError))!.SetValue(
                page.PrinterActions,
                "The agent did not answer in time. It may still finish what was asked. Check that it is running before you try again.");
            Dispatcher.UIThread.RunJobs();

            var retry = card.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Try again"));
            var right = retry.TranslatePoint(new Point(retry.Bounds.Width, 0), card);
            Assert.NotNull(right);
            Assert.True(right.Value.X <= card.Bounds.Width, $"the button ends at {right.Value.X}, the card is {card.Bounds.Width} wide");
            window.Close();
        });
    }

    [Fact]
    public async Task More_nozzles_do_not_make_the_temperatures_taller()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, view, page) = Show(1100);
            var card = Named<Border>(view, "TemperaturesCard");
            var height = card.Bounds.Height;

            page.Item.ShowTemperatures(
            [
                .. Enumerable.Range(0, 5).Select(i => new MainTemperature(
                    new TemperatureSensor($"t{i}", TemperatureRole.Nozzle, 200), $"Nozzle {i + 1}", IsActive: false)),
                new MainTemperature(new TemperatureSensor("bed", TemperatureRole.Bed, 60), "Bed", IsActive: false),
            ]);
            Dispatcher.UIThread.RunJobs();

            var tiles = Named<WrapPanel>(view, "TemperatureTiles").Children;
            Assert.Equal(6, tiles.Count);
            Assert.Single(tiles.Select(t => t.Bounds.Y).Distinct());
            Assert.Equal(height, card.Bounds.Height);
            window.Close();
        });
    }

    [Theory]
    [InlineData(1920, 1)]
    [InlineData(1100, 1)]
    [InlineData(600, 1)]
    [InlineData(380, 2)]
    public async Task The_temperature_tiles_keep_their_width_and_wrap_when_the_page_is_narrow(double width, int rows)
    {
        await HeadlessUi.Run(() =>
        {
            var (window, view, _) = Show(width);

            var tiles = Named<WrapPanel>(view, "TemperatureTiles").Children;
            Assert.Equal(3, tiles.Count);
            Assert.All(tiles, tile => Assert.Equal(128, tile.Bounds.Width));
            Assert.Equal(rows, tiles.Select(t => t.Bounds.Y).Distinct().Count());
            window.Close();
        });
    }

    [Fact]
    public async Task Nothing_of_the_overview_is_wider_than_the_page_at_a_narrow_width()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, view, _) = Show(400);
            var grid = Named<Panel>(view, "OverviewCards");

            // The cards share the panel, which has to fit in the window; none of them may push it out.
            Assert.True(grid.Bounds.Width <= window.Width, $"the panel is {grid.Bounds.Width} wide, the window {window.Width}");
            foreach (var card in new[] { Named<Border>(view, "JobCard"), Named<Border>(view, "TemperaturesCard") })
            {
                Assert.True(card.Bounds.Right <= grid.Bounds.Width + 1, $"{card.Name} reaches {card.Bounds.Right}, the panel is {grid.Bounds.Width} wide");
            }

            window.Close();
        });
    }

    [Fact]
    public async Task A_file_row_gives_up_its_date_and_estimated_time_but_not_its_size_on_a_narrow_page()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, view, page) = Show(1100);
            page.SelectedTabIndex = (int)PrinterPageTab.Files;
            var file = new PrintMetadataListItem(new PrintMetadata("benchy.gcode", 1, "PLA", 0.4, 5400), []);
            page.FileRows.Add(new PrinterFileRowViewModel(file, (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, () => true));
            Dispatcher.UIThread.RunJobs();

            var optional = view.GetVisualDescendants().OfType<StackPanel>().Where(p => p.Classes.Contains("file-estimate")).ToList();
            var size = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Size");
            Assert.Equal(2, optional.Count);
            Assert.All(optional, p => Assert.True(p.IsEffectivelyVisible));

            Resize(window, 500);

            Assert.All(optional, p => Assert.False(p.IsEffectivelyVisible));
            Assert.True(size.IsEffectivelyVisible);
            window.Close();
        });
    }

    [Fact]
    public async Task Every_chart_toggle_stays_inside_the_page_when_a_printer_has_many_sensors()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, view, page) = Show(500);
            page.TemperatureChart.Describe(
                [.. Enumerable.Range(0, 10).Select(i => new ChartSensor($"temperature_sensor sensor_{i}", $"sensor_{i}", ShownByDefault: false))]);
            Dispatcher.UIThread.RunJobs();

            var toggles = view.GetVisualDescendants().OfType<ToggleButton>().Where(t => t.Classes.Contains("chip")).ToList();
            Assert.Equal(10, toggles.Count);
            Assert.All(toggles, t =>
            {
                var right = t.TranslatePoint(new Point(t.Bounds.Width, 0), view);
                Assert.NotNull(right);
                Assert.True(right.Value.X <= view.Bounds.Width, $"{t.Content} ends at {right.Value.X}, past {view.Bounds.Width}");
            });
            window.Close();
        });
    }

    [Fact]
    public async Task The_figures_of_the_prints_line_up_whatever_their_notes_say()
    {
        await HeadlessUi.Run(() =>
        {
            var page = DesignData.PrinterPage;
            var view = new PrinterPageView { DataContext = page };
            var window = new Window { Content = view, Width = 1400, Height = 2000 };
            try
            {
                window.Show();
                page.SelectedTabIndex = (int)PrinterPageTab.History;
                Dispatcher.UIThread.RunJobs();

                var rows = view.GetVisualDescendants().OfType<VirtualizingStackPanel>().Single();
                var columns = rows.Children
                    .Select(row => row.GetVisualDescendants().OfType<Grid>().First())
                    .Select(grid => string.Join(' ', grid.ColumnDefinitions.Select(c => c.ActualWidth)))
                    .ToList();
                Assert.Equal(page.History!.Jobs.Count, columns.Count);
                Assert.True(page.History.Jobs.Select(job => job.DurationNote).Distinct().Count() > 1);
                Assert.Single(columns.Distinct());
            }
            finally
            {
                window.Close();
            }
        });
    }

    // Sizes at which one row more or fewer fits on the page, depending on how the text of the others wraps. The rows'
    // columns must not depend on which rows are made, or the layout never settles and Avalonia throws.
    [Theory]
    [InlineData(PrinterPageTab.Events, 440, 410, 440, 410)]
    [InlineData(PrinterPageTab.Events, 1100, 900, 450, 400)]
    [InlineData(PrinterPageTab.Events, 1100, 900, 360, 490)]
    [InlineData(PrinterPageTab.History, 760, 980, 760, 980)]
    [InlineData(PrinterPageTab.History, 1250, 740, 1250, 740)]
    [InlineData(PrinterPageTab.History, 1100, 900, 810, 840)]
    [InlineData(PrinterPageTab.History, 1100, 900, 780, 850)]
    public async Task The_layout_settles_when_the_rows_that_fit_depend_on_how_their_text_wraps(
        PrinterPageTab tab, double width, double height, double newWidth, double newHeight)
    {
        await HeadlessUi.Run(() =>
        {
            var page = DesignData.PrinterPage;
            var view = new PrinterPageView { DataContext = page };
            var window = new Window { Content = view, Width = width, Height = height };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();

                page.SelectedTabIndex = (int)tab;
                Dispatcher.UIThread.RunJobs();
                (window.Width, window.Height) = (newWidth, newHeight);
                Dispatcher.UIThread.RunJobs();

                var rows = view.GetVisualDescendants().OfType<VirtualizingStackPanel>().Single();
                Assert.Equal(0, rows.FirstRealizedIndex);
                Assert.True(rows.IsMeasureValid && rows.IsArrangeValid);
            }
            finally
            {
                // A window whose layout does not settle fails every later test as well.
                window.Close();
            }
        });
    }
}
