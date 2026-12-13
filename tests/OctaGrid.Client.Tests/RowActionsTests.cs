using Avalonia;
using Avalonia.Automation;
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
using OctaGrid.Protocol.Permissions;

namespace OctaGrid.Client.Tests;

/// <summary>Right-clicking a row opens the menu its "More actions" button opens.</summary>
[Collection(UiCollection.Name)]
public class RowActionsTests
{
    private static (Window Window, Button More) Show(WorkspacePermissions? permissions = null)
    {
        var file = new PrintMetadataListItem(new PrintMetadata("benchy.gcode", 1024, "PLA", 0.4, 5400), []);
        var row = new PrinterFileRowViewModel(file, (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, () => true, permissions);
        var control = new PrinterFileRow { DataContext = row };
        var window = new Window { Content = control, Width = 900, Height = 200 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var more = control.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "More actions");
        return (window, more);
    }

    private static void RightClickOnTheName(Window window)
    {
        var name = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "benchy.gcode");
        var point = name.TranslatePoint(new Point(4, 4), window)!.Value;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public async Task A_right_click_on_the_row_opens_the_more_actions_menu()
    {
        await HeadlessUi.Run(() =>
        {
            var (window, more) = Show();

            RightClickOnTheName(window);

            Assert.True(more.Flyout!.IsOpen);
            more.Flyout.Hide();
            window.Close();
        });
    }

    [Fact]
    public async Task A_right_click_opens_nothing_when_the_user_may_not_see_the_menu()
    {
        await HeadlessUi.Run(() =>
        {
            var state = new ApplicationState(new InMemorySettingsStore())
            {
                SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = [Permission.View] },
            };
            var (window, more) = Show(new WorkspacePermissions(state));

            RightClickOnTheName(window);

            Assert.False(more.Flyout!.IsOpen);
            window.Close();
        });
    }
}
