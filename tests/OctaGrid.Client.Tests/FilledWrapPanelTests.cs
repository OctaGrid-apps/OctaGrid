using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using OctaGrid.Client.Controls;

namespace OctaGrid.Client.Tests;

/// <summary>The panel that lays out the places: rows that end at the same edge.</summary>
[Collection(UiCollection.Name)]
public class FilledWrapPanelTests
{
    [Fact]
    public Task A_full_row_shares_the_room_that_is_left() => HeadlessUi.RunAsync(() =>
    {
        Assert.Equal([new Rect(0, 0, 245, 50), new Rect(255, 0, 245, 50)], Arrange(500, 200, 200));
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_row_with_room_for_another_keeps_the_widths() => HeadlessUi.RunAsync(() =>
    {
        Assert.Equal([new Rect(0, 0, 200, 50)], Arrange(500, 200));
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_last_row_lines_up_with_the_row_above() => HeadlessUi.RunAsync(() =>
    {
        Assert.Equal(
            [new Rect(0, 0, 245, 50), new Rect(255, 0, 245, 50), new Rect(0, 60, 245, 50)],
            Arrange(500, 200, 200, 200));
        return Task.CompletedTask;
    });

    [Fact]
    public Task One_that_is_too_wide_gets_the_whole_row() => HeadlessUi.RunAsync(() =>
    {
        Assert.Equal([new Rect(0, 0, 500, 50), new Rect(0, 60, 500, 50)], Arrange(500, 900, 450));
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_last_row_that_cannot_line_up_keeps_its_widths() => HeadlessUi.RunAsync(() =>
    {
        Assert.Equal([new Rect(0, 0, 500, 50), new Rect(0, 60, 200, 50)], Arrange(500, 300, 200));
        return Task.CompletedTask;
    });

    [Fact]
    public Task One_that_grows_gets_the_room_it_needs() => HeadlessUi.RunAsync(() =>
    {
        var content = new Border { Width = 200, Height = 50 };
        var child = new Border { Child = content };
        var panel = new FilledWrapPanel { ItemSpacing = 10, LineSpacing = 10 };
        panel.Children.Add(child);
        var window = new Window { Width = 500, Height = 200, Content = panel };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(200, child.Bounds.Width);

        content.Width = 240;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(240, child.Bounds.Width);
        window.Close();
        return Task.CompletedTask;
    });

    private static IEnumerable<Rect> Arrange(double width, params double[] children)
    {
        var panel = new FilledWrapPanel { ItemSpacing = 10, LineSpacing = 10 };
        panel.Children.AddRange(children.Select(w => new Border { MinHeight = 50, Child = new Border { Width = w } }));
        panel.Measure(new Size(width, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, width, panel.DesiredSize.Height));
        return panel.Children.Select(c => c.Bounds);
    }
}
