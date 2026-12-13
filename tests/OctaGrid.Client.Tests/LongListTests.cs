using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;

namespace OctaGrid.Client.Tests;

/// <summary>A long list inside a page that scrolls as a whole still makes rows only for what is on screen.</summary>
[Collection(UiCollection.Name)]
public class LongListTests
{
    private const int FileCount = 300;

    private static async Task<(Window Window, LibraryView View, LibraryViewModel Page, ItemsControl Files)> ShowLongLibrary()
    {
        var library = new LibraryViewModelTests.FakeLibrary();
        for (var i = 0; i < FileCount; i++)
        {
            library.AddFile($"part-{i:000}.gcode");
        }

        var state = new ApplicationState(new InMemorySettingsStore(new ClientSettings()))
        {
            SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Test" },
        };
        var page = new LibraryViewModel(library, state, new ByteArrayImageCache(), new PrinterPageTabsTests.RecordingNotifications());
        await page.LoadDataCommand.ExecuteAsync(null);
        var view = new LibraryView { DataContext = page };
        var window = new Window { Content = view, Width = 1000, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var files = view.GetVisualDescendants().OfType<ItemsControl>().Single(list => ReferenceEquals(list.ItemsSource, page.Files));
        return (window, view, page, files);
    }

    [Fact]
    public async Task The_library_makes_rows_only_for_the_files_on_screen_and_scrolls_to_the_last()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (window, view, page, files) = await ShowLongLibrary();
            Assert.Equal(FileCount, page.Files.Count);
            Assert.InRange(files.GetRealizedContainers().Count(), 1, 30);

            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().First();
            scroll.Offset = new Vector(0, scroll.Extent.Height);
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(files.GetRealizedContainers(), row => ReferenceEquals(row.DataContext, page.Files[^1]));
            Assert.InRange(files.GetRealizedContainers().Count(), 1, 30);
            window.Close();
        });
    }

    [Fact]
    public async Task Tab_and_shift_tab_move_row_by_row_past_the_rows_that_were_on_screen()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (window, _, page, files) = await ShowLongLibrary();
            const int Steps = 40;
            Assert.True(files.GetRealizedContainers().Count() < Steps, "The test needs rows that are not made at first.");

            void Press(RawInputModifiers modifiers)
            {
                for (var i = 0; i < Steps; i++)
                {
                    window.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
                    window.KeyRelease(Key.Tab, modifiers, PhysicalKey.Tab, null);
                    Dispatcher.UIThread.RunJobs();
                }
            }

            object? FocusedRow() => (window.FocusManager?.GetFocusedElement() as Control)?.DataContext;

            files.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "FileMenuButton").Focus(NavigationMethod.Tab);
            Press(RawInputModifiers.None);
            var forward = FocusedRow();
            Press(RawInputModifiers.Shift);

            Assert.Same(page.Files[Steps], forward);
            Assert.Same(page.Files[0], FocusedRow());
            window.Close();
        });
    }

    [Theory]
    [InlineData("rows-gap-2", 8)]
    [InlineData("rows-card-content", 12)]
    public async Task A_row_added_at_the_top_keeps_every_row_after_the_first_spaced(string listClass, double gap)
    {
        await HeadlessUi.Run(() =>
        {
            var rows = new ObservableCollection<string> { "b", "c" };
            var list = new ItemsControl
            {
                ItemsSource = rows,
                ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
                ItemTemplate = new FuncDataTemplate<string>((text, _) => new TextBlock { Text = text }),
            };
            list.Classes.Add(listClass);
            var window = new Window { Content = new ScrollViewer { Content = list }, Width = 300, Height = 300 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            rows.Insert(0, "a");
            Dispatcher.UIThread.RunJobs();

            var tops = Enumerable.Range(0, rows.Count).Select(i => list.ContainerFromIndex(i)!.Margin.Top).ToList();
            Assert.Equal([0, gap, gap], tops);
            window.Close();
        });
    }
}
