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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Materials_that_could_not_be_read_are_read_again_from_the_search_that_kept_the_focus(bool withKeyboard)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var client = new PrintHistoryViewModelTests.FakeHistory { Materials = ["PLA"], StatisticsFails = new InvalidOperationException("boom") };
            var state = new ApplicationState(new InMemorySettingsStore(new ClientSettings()))
            {
                SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Test" },
            };
            var history = new PrintHistoryViewModel(client, state, new ByteArrayImageCache());
            await history.LoadDataCommand.ExecuteAsync(null);
            var window = new Window { Content = new PrintHistoryPanel { DataContext = history }, Width = 1000, Height = 700 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var search = window.GetVisualDescendants().OfType<AutoCompleteBox>().Single(b => b.Name == "MaterialSearch");
            var point = search.TranslatePoint(new Point(20, search.Bounds.Height / 2), window)!.Value;

            async Task Read()
            {
                Dispatcher.UIThread.RunJobs();
                await (history.LoadMaterialsCommand.ExecutionTask ?? Task.CompletedTask);
                Dispatcher.UIThread.RunJobs();
            }

            // The read fails between the press and the release, which must not ask for another.
            window.MouseDown(point, MouseButton.Left);
            await Read();
            window.MouseUp(point, MouseButton.Left);
            await Read();
            Assert.Single(client.StatisticsQueries);
            Assert.True(search.IsKeyboardFocusWithin);

            client.StatisticsFails = null;
            if (withKeyboard)
            {
                window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            }
            else
            {
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }

            // The panel opens the list some time after the read.
            await Signals.Until(search, () => search.IsDropDownOpen);

            Assert.Equal(2, client.StatisticsQueries.Count);
            window.Close();
        });
    }

    [Fact]
    public async Task Typing_after_a_failed_read_of_the_materials_does_not_ask_again_for_each_letter()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var client = new PrintHistoryViewModelTests.FakeHistory { Materials = ["PLA"] };
            var state = new ApplicationState(new InMemorySettingsStore(new ClientSettings()))
            {
                SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Test" },
            };
            var history = new PrintHistoryViewModel(client, state, new ByteArrayImageCache());
            await history.LoadDataCommand.ExecuteAsync(null);
            await history.LoadMaterialsCommand.ExecuteAsync(null);
            await history.LoadDataCommand.ExecuteAsync(null);
            client.StatisticsFails = new InvalidOperationException("boom");
            var window = new Window { Content = new PrintHistoryPanel { DataContext = history }, Width = 1000, Height = 700 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var search = window.GetVisualDescendants().OfType<AutoCompleteBox>().Single(b => b.Name == "MaterialSearch");

            search.Focus();
            // "X" matches nothing, which closes the list, and deleting it opens the list again.
            foreach (var letter in new[] { "", "P", "X", "\b", "L", "A" })
            {
                if (letter == "\b")
                {
                    window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                }
                else if (letter.Length > 0)
                {
                    window.KeyTextInput(letter);
                }

                Dispatcher.UIThread.RunJobs();
                await (history.LoadMaterialsCommand.ExecutionTask ?? Task.CompletedTask);
            }

            Assert.Equal("PLA", search.Text);
            Assert.Equal(2, client.StatisticsQueries.Count);
            window.Close();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_search_for_a_material_not_listed_yet_is_tried_again_on_request_after_a_failed_read(bool withKeyboard)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var client = new PrintHistoryViewModelTests.FakeHistory { Materials = ["PLA"] };
            var state = new ApplicationState(new InMemorySettingsStore(new ClientSettings()))
            {
                SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Test" },
            };
            var history = new PrintHistoryViewModel(client, state, new ByteArrayImageCache());
            await history.LoadDataCommand.ExecuteAsync(null);
            await history.LoadMaterialsCommand.ExecuteAsync(null);
            await history.LoadDataCommand.ExecuteAsync(null);
            client.StatisticsFails = new InvalidOperationException("boom");
            var window = new Window { Content = new PrintHistoryPanel { DataContext = history }, Width = 1000, Height = 700 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var search = window.GetVisualDescendants().OfType<AutoCompleteBox>().Single(b => b.Name == "MaterialSearch");
            search.Focus();
            await Signals.Until(history, () => history.HasStatisticsError);
            window.KeyTextInput("TPU");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, client.StatisticsQueries.Count);
            Assert.False(search.IsDropDownOpen);

            client.StatisticsFails = null;
            client.Materials = ["PLA", "TPU"];
            if (withKeyboard)
            {
                window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            }
            else
            {
                // The search can be narrower once its text has replaced the placeholder.
                var point = search.TranslatePoint(new Point(20, search.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }

            Assert.False(history.HasStatisticsError);
            await Signals.Until(history, () => history.MaterialChoices.Count == 2);
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Dispatcher.UIThread.RunJobs();

            Assert.True(search.IsDropDownOpen);
            Assert.Equal(3, client.StatisticsQueries.Count);
            Assert.Equal("TPU", search.Text);
            window.Close();
        });
    }

    [Theory]
    [InlineData(Key.Down, PhysicalKey.ArrowDown)]
    [InlineData(Key.F4, PhysicalKey.F4)]
    public async Task A_key_that_opens_the_search_keeps_the_chosen_material_after_a_failed_read(Key key, PhysicalKey physicalKey)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (window, search, history, client) = await MaterialsFailedToReload();
            history.SearchedMaterial = history.MaterialChoices[1];
            await history.Reloading;
            Dispatcher.UIThread.RunJobs();
            search.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();

            window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
            Dispatcher.UIThread.RunJobs();

            Assert.True(search.IsDropDownOpen);
            Assert.Equal("PETG", history.SearchedMaterial?.Material);
            Assert.Equal(2, client.StatisticsQueries.Count);
            window.Close();
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("P")]
    public async Task A_search_closed_while_its_materials_are_read_again_stays_closed(string text)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (window, search, history, client) = await MaterialsFailedToReload();
            if (text.Length > 0)
            {
                window.KeyTextInput(text);
            }

            search.IsDropDownOpen = false;
            var answer = client.HoldAnswers();
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Assert.True(search.IsDropDownOpen);
            Assert.True(history.IsStatisticsLoading);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            answer.SetResult();
            await Signals.Until(history, () => history.HasStatisticsError);
            // The panel goes on after the read once the command has ended.
            for (var i = 0; i < 5; i++)
            {
                await Task.Yield();
                Dispatcher.UIThread.RunJobs();
            }

            Assert.False(search.IsDropDownOpen);
            Assert.Equal(3, client.StatisticsQueries.Count);
            window.Close();
        });
    }

    // The search has the focus and still lists the materials of an earlier read.
    private static async Task<(Window Window, AutoCompleteBox Search, PrintHistoryViewModel History, PrintHistoryViewModelTests.FakeHistory Client)> MaterialsFailedToReload()
    {
        var client = new PrintHistoryViewModelTests.FakeHistory { Materials = ["ABS", "PETG", "PLA"] };
        var state = new ApplicationState(new InMemorySettingsStore(new ClientSettings()))
        {
            SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Test" },
        };
        var history = new PrintHistoryViewModel(client, state, new ByteArrayImageCache());
        await history.LoadDataCommand.ExecuteAsync(null);
        await history.LoadMaterialsCommand.ExecuteAsync(null);
        await history.LoadDataCommand.ExecuteAsync(null);
        client.StatisticsFails = new InvalidOperationException("boom");
        var window = new Window { Content = new PrintHistoryPanel { DataContext = history }, Width = 1000, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var search = window.GetVisualDescendants().OfType<AutoCompleteBox>().Single(b => b.Name == "MaterialSearch");
        search.Focus();
        await Signals.Until(history, () => history.HasStatisticsError);
        Dispatcher.UIThread.RunJobs();
        return (window, search, history, client);
    }

    [Fact]
    public async Task The_material_search_opens_by_itself_once_its_materials_are_read_with_the_statistics_closed()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var client = new PrintHistoryViewModelTests.FakeHistory { Materials = ["PETG", "PLA"] };
            var state = new ApplicationState(new InMemorySettingsStore(new ClientSettings()))
            {
                SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Test" },
            };
            var history = new PrintHistoryViewModel(client, state, new ByteArrayImageCache());
            await history.LoadDataCommand.ExecuteAsync(null);
            var window = new Window { Content = new PrintHistoryPanel { DataContext = history }, Width = 1000, Height = 700 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.GetVisualDescendants().OfType<Expander>().Single().IsExpanded);
            Assert.Empty(client.StatisticsQueries);
            var search = window.GetVisualDescendants().OfType<AutoCompleteBox>().Single(b => b.Name == "MaterialSearch");
            var point = search.TranslatePoint(new Point(20, search.Bounds.Height / 2), window)!.Value;
            var answer = client.HoldAnswers();

            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.False(search.IsDropDownOpen);
            answer.SetResult();
            await Signals.Until(search, () => search.IsDropDownOpen);

            Assert.Equal(["PETG", "PLA"], history.MaterialChoices.Select(m => m.Material));
            Assert.Single(client.StatisticsQueries);

            // Listed again after a print changed, the open list stays open with the new materials.
            search.IsDropDownOpen = false;
            client.Materials = ["PETG", "PLA", "TPU"];
            await history.LoadDataCommand.ExecuteAsync(null);
            search.IsDropDownOpen = true;
            await history.StatisticsReading;
            Dispatcher.UIThread.RunJobs();

            Assert.True(search.IsDropDownOpen);
            Assert.Equal(["PETG", "PLA", "TPU"], history.MaterialChoices.Select(m => m.Material));
            window.Close();
        });
    }
}
