using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Controls;
using OctaGrid.Client.DesignTime;

namespace OctaGrid.Client.Tests;

[Collection(UiCollection.Name)]
public class PrintHistoryPanelTests
{
    [Fact]
    public async Task Each_click_on_a_search_filter_opens_or_closes_it_and_a_chosen_item_still_lists_every_item()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var history = DesignData.History;
            await history.LoadDataCommand.ExecuteAsync(null);
            var window = new Window { Content = new PrintHistoryPanel { DataContext = history }, Width = 1000, Height = 700 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var search = window.GetVisualDescendants().OfType<AutoCompleteBox>().First(b => b.Classes.Contains("history-search"));
            var point = search.TranslatePoint(new Point(20, search.Bounds.Height / 2), window)!.Value;

            void Click()
            {
                window.MouseDown(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }

            var opened = new List<bool>();
            for (var i = 0; i < 3; i++)
            {
                Click();
                opened.Add(search.IsDropDownOpen);
            }

            search.SelectedItem = history.PrinterChoices[0];
            search.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();
            Click();

            Assert.Equal([true, false, true], opened);
            Assert.True(search.IsDropDownOpen);
            Assert.All(history.PrinterChoices, printer => Assert.True(search.ItemFilter!(search.Text, printer)));
        });
    }
}
