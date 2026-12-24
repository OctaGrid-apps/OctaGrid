using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Controls;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;

namespace OctaGrid.Client.Tests;

/// <summary>A toggle in a settings card has its label before the switch and otherwise looks like any other toggle.</summary>
[Collection(UiCollection.Name)]
public class SettingsToggleTests
{
    private static T Part<T>(ToggleSwitch toggle, string name)
        where T : Control =>
        toggle.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Layout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public async Task The_switch_ends_its_card_with_the_label_before_it()
    {
        await HeadlessUi.RunAsync(() =>
        {
            var viewModel = new SettingsViewModel(new InMemorySettingsStore(), new ApplicationState(new InMemorySettingsStore()));
            var window = new Window { Content = new SettingsView { DataContext = viewModel }, Width = 900, Height = 900 };
            window.Show();
            Layout(window);

            var toggles = window.GetVisualDescendants().OfType<ToggleSwitch>().Where(t => t.IsEffectivelyVisible).ToList();
            Assert.NotEmpty(toggles);
            foreach (var toggle in toggles)
            {
                var card = toggle.FindAncestorOfType<SettingsCard>()!;
                var switchArea = Part<Border>(toggle, "OuterBorder");
                var left = switchArea.TranslatePoint(new Point(0, 0), card)!.Value.X;

                Assert.Equal(card.Bounds.Width - card.Padding.Right - card.BorderThickness.Right, left + switchArea.Bounds.Width, 1.0);
                var label = Part<Control>(toggle, toggle.IsChecked == true ? "PART_OnContentPresenter" : "PART_OffContentPresenter");
                Assert.True(label.TranslatePoint(new Point(label.Bounds.Width, 0), card)!.Value.X <= left);
            }

            window.Close();
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task The_knob_matches_a_toggle_outside_a_card()
    {
        await HeadlessUi.RunAsync(() =>
        {
            var inCard = new ToggleSwitch();
            var outside = new ToggleSwitch();
            var window = new Window
            {
                Content = new StackPanel { Orientation = Orientation.Vertical, Children = { new SettingsCard { Content = inCard }, outside } },
                Width = 700,
                Height = 300,
            };
            window.Show();
            Layout(window);

            Assert.Equal(Part<Ellipse>(outside, "SwitchKnobOff").Bounds.Size, Part<Ellipse>(inCard, "SwitchKnobOff").Bounds.Size);
            window.Close();
            return Task.CompletedTask;
        });
    }
}
