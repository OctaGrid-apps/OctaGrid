using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Client.Tests;

/// <summary>The card that floats over the printer page while the page's own print controls are scrolled out of view.</summary>
[Collection(UiCollection.Name)]
public class PrinterPageStickyCardTests
{
    private sealed record Shown(Window Window, PrinterPageView View, PrinterPageViewModel Page)
    {
        public ScrollViewer Scroll { get; } = Named<ScrollViewer>(View, "PageScroll");

        public Border Card { get; } = Named<Border>(View, "StickyCard");

        public Control Header { get; } = Named<ContentControl>(View, "PageControls");

        /// <summary>The scroll offset at which the last of the header's buttons leaves the view.</summary>
        public double Threshold =>
            Header.TranslatePoint(new Point(0, Header.Bounds.Height), (Visual)Scroll.Content!)!.Value.Y;

        public void ScrollTo(double offset)
        {
            Scroll.Offset = new Vector(0, offset);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(offset, Scroll.Offset.Y, 1);
        }
    }

    private static T Named<T>(Control root, string name)
        where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static Shown Show(double width = 1100, PrinterPageViewModel? page = null)
    {
        page ??= DesignData.PrinterPage;
        var view = new PrinterPageView { DataContext = page };
        var window = new Window { Content = view, Width = width, Height = 400 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var shown = new Shown(window, view, page);

        // Without the animation the card reaches its end state at once, whatever the clock says.
        shown.Card.Transitions = null;
        return shown;
    }

    private static List<Button> Buttons(Control root) => [.. root.GetVisualDescendants().OfType<Button>()];

    [Fact]
    public async Task The_card_shows_only_once_the_page_controls_are_out_of_view()
    {
        await HeadlessUi.Run(() =>
        {
            var shown = Show();
            Assert.False(shown.Card.IsVisible);

            shown.ScrollTo(shown.Threshold - 1);
            Assert.False(shown.Card.IsVisible);

            shown.ScrollTo(shown.Threshold);
            Assert.True(shown.Card.IsVisible);
            Assert.True(shown.Card.IsHitTestVisible);
            Assert.True(shown.Card.Opacity > 0.9);
            shown.Window.Close();
        });
    }

    [Fact]
    public async Task The_card_leaves_the_page_when_the_controls_are_back_in_view()
    {
        await HeadlessUi.Run(() =>
        {
            var shown = Show();
            shown.ScrollTo(shown.Threshold + 50);

            shown.ScrollTo(0);

            Assert.False(shown.Card.IsVisible);
            Assert.False(shown.Card.IsHitTestVisible);
            shown.Window.Close();
        });
    }

    [Fact]
    public async Task Scrolling_back_and_forth_near_the_threshold_does_not_toggle_the_card()
    {
        await HeadlessUi.Run(() =>
        {
            var shown = Show();
            shown.ScrollTo(shown.Threshold + 1);
            var changes = 0;
            shown.Card.PropertyChanged += (_, e) => changes += e.Property == Visual.OpacityProperty || e.Property == Visual.IsVisibleProperty ? 1 : 0;

            for (var i = 0; i < 5; i++)
            {
                shown.ScrollTo(shown.Threshold - 6);
                shown.ScrollTo(shown.Threshold + 6);
            }

            Assert.Equal(0, changes);
            shown.Window.Close();
        });
    }

    [Theory]
    [InlineData(UniversalPrinterState.Idle)]
    [InlineData(UniversalPrinterState.Preparing)]
    [InlineData(UniversalPrinterState.Printing)]
    [InlineData(UniversalPrinterState.Paused)]
    [InlineData(UniversalPrinterState.Offline)]
    public async Task The_card_buttons_do_what_the_page_controls_do_and_in_the_same_states(UniversalPrinterState state)
    {
        await HeadlessUi.Run(() =>
        {
            var shown = Show();
            shown.ScrollTo(shown.Threshold + 50);
            shown.Page.Item.State = state;
            Dispatcher.UIThread.RunJobs();

            var card = Buttons(shown.Card);
            var header = Buttons(shown.Header);
            Assert.Equal([shown.Page.Item.CanStop, shown.Page.Item.CanStartPause], card.Select(b => b.IsEffectivelyEnabled));
            Assert.Equal(["Stop print", shown.Page.Item.StartPauseLabel], card.Select(AutomationProperties.GetName));
            Assert.Equal(header.Select(b => b.Command), card.Select(b => b.Command));
            Assert.Equal(header.Select(b => b.IsEffectivelyEnabled), card.Select(b => b.IsEffectivelyEnabled));
            shown.Window.Close();
        });
    }

    [Fact]
    public async Task A_reader_sees_the_card_without_its_buttons()
    {
        await HeadlessUi.Run(() =>
        {
            var state = new ApplicationState(new InMemorySettingsStore())
            {
                SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = [Permission.View] },
            };
            var card = new PrinterDashboardCardViewModel(
                DesignData.PrintingIdex(), new DesignPrinterCommandsClient(), new ByteArrayImageCache(), permissions: new WorkspacePermissions(state));
            var shown = Show(page: new PrinterPageViewModel(card, () => { }, new InMemorySettingsStore()));

            shown.ScrollTo(shown.Threshold + 50);

            Assert.True(shown.Card.IsVisible);
            Assert.All(Buttons(shown.Card), b => Assert.False(b.IsEffectivelyVisible));
            shown.Window.Close();
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_card_fits_a_narrow_page_and_keeps_its_buttons_beside_a_long_name(bool connectorAvailable)
    {
        await HeadlessUi.Run(() =>
        {
            var shown = Show(width: 340);
            shown.Page.Item.Name = "A printer with a very long name that does not fit in a narrow window";
            shown.Page.Item.IsConnectorAvailable = connectorAvailable;
            Dispatcher.UIThread.RunJobs();
            shown.ScrollTo(shown.Threshold + 50);

            var name = shown.Card.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == shown.Page.Item.Name);
            var nameRight = name.TranslatePoint(new Point(name.Bounds.Width, 0), shown.View)!.Value.X;
            Assert.All(Buttons(shown.Card), b =>
            {
                Assert.True(b.TranslatePoint(default, shown.View)!.Value.X >= nameRight);
                Assert.True(b.TranslatePoint(new Point(b.Bounds.Width, 0), shown.View)!.Value.X <= shown.View.Bounds.Width);
            });
            shown.Window.Close();
        });
    }

    [Fact]
    public async Task A_control_scrolled_into_view_is_not_left_under_the_card()
    {
        await HeadlessUi.Run(() =>
        {
            var shown = Show();
            var target = Named<Border>(shown.View, "TemperaturesCard").GetVisualDescendants().OfType<TextBlock>().First();
            var top = target.TranslatePoint(default, (Visual)shown.Scroll.Content!)!.Value.Y;
            shown.ScrollTo(top + 40);

            target.BringIntoView();
            Dispatcher.UIThread.RunJobs();

            Assert.True(shown.Card.IsVisible);
            Assert.True(target.TranslatePoint(default, shown.View)!.Value.Y >= shown.Card.Bounds.Bottom);
            shown.Window.Close();
        });
    }

    [Fact]
    public async Task The_mouse_wheel_scrolls_the_page_while_the_pointer_is_over_the_card()
    {
        await HeadlessUi.Run(() =>
        {
            var shown = Show();
            shown.ScrollTo(shown.Threshold + 50);
            var overCard = shown.Card.TranslatePoint(new Point(shown.Card.Bounds.Width / 2, shown.Card.Bounds.Height / 2), shown.Window)!.Value;
            var start = shown.Scroll.Offset.Y;

            shown.Window.MouseWheel(overCard, new Vector(0, -1));
            Dispatcher.UIThread.RunJobs();
            var down = shown.Scroll.Offset.Y;
            Assert.True(down > start, $"wheeling down left the page at {down}");

            shown.Window.MouseWheel(overCard, new Vector(0, 1));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(start, shown.Scroll.Offset.Y, 1);
            shown.Window.Close();
        });
    }

    private static void Animate(Shown shown, TimeSpan duration) =>
        shown.Card.Transitions = [new DoubleTransition { Property = Visual.OpacityProperty, Duration = duration }];

    private static void TickUntil(Func<bool> condition) =>
        Assert.True(SpinWait.SpinUntil(
            () =>
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                return condition();
            },
            TimeSpan.FromSeconds(10)));

    [Fact]
    public async Task A_card_that_is_still_fading_in_fades_out_instead_of_vanishing()
    {
        await HeadlessUi.Run(() =>
        {
            var shown = Show();
            // Long enough to be caught before its end, however slow the machine is.
            Animate(shown, TimeSpan.FromHours(1));
            shown.ScrollTo(shown.Threshold + 50);
            TickUntil(() => shown.Card.Opacity > 0);

            shown.ScrollTo(0);

            Assert.True(shown.Card.IsVisible);
            Assert.True(shown.Card.Opacity > 0);
            Assert.False(shown.Card.IsHitTestVisible);
            shown.Window.Close();
        });
    }

    [Fact]
    public async Task A_card_hidden_before_its_first_animation_frame_leaves_the_page()
    {
        await HeadlessUi.Run(() =>
        {
            var shown = Show();
            Animate(shown, TimeSpan.FromMilliseconds(1));
            shown.Scroll.Offset = new Vector(0, shown.Threshold + 50);
            shown.View.UpdateLayout();
            Assert.True(shown.Card.IsVisible);
            Assert.Equal(0, shown.Card.Opacity);

            shown.Scroll.Offset = default;
            shown.View.UpdateLayout();

            TickUntil(() => !shown.Card.IsVisible);
            shown.Window.Close();
        });
    }
}
