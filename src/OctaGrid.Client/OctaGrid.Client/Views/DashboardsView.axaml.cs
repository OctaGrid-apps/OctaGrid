using Avalonia.Controls;
using Avalonia.Input;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Views;

[ViewFor(typeof(DashboardsViewModel))]
public partial class DashboardsView : ContentPage
{
    public DashboardsView()
    {
        InitializeComponent();
        // The owner of the page supplies its view model (see NavigationRailItem.PageDataContext).
        Loaded += async (_, _) =>
        {
            if (DataContext is DashboardsViewModel viewModel)
            {
                await viewModel.ShowCommand.ExecuteAsync(null);
            }
        };
        Unloaded += (_, _) => (DataContext as DashboardsViewModel)?.Places.EndArrangingCommand.Execute(null);
        foreach (var item in ((MenuFlyout)SortButton.Flyout!).Items.OfType<MenuItem>())
        {
            // A menu item marks its click as handled after it ran its command.
            item.AddHandler(MenuItem.ClickEvent, (_, _) => CardsScroll.ScrollToHome(), handledEventsToo: true);
        }

        CardsScroll.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsPointerOverProperty || e.Property == IsKeyboardFocusWithinProperty)
            {
                TellWhetherCardsAreInUse();
            }

            if (e.Property == IsKeyboardFocusWithinProperty && !CardsScroll.IsKeyboardFocusWithin)
            {
                ForgetWhereTabLeft();
            }
        };
        DataContextChanged += (_, _) => TellWhetherCardsAreInUse();
    }

    // Tab would come back to the control it left from and skip the cards before it.
    private void ForgetWhereTabLeft()
    {
        KeyboardNavigation.SetTabOnceActiveElement(CardsList, null);
        foreach (var container in CardsList.GetRealizedContainers())
        {
            KeyboardNavigation.SetTabOnceActiveElement(container, null);
        }
    }

    private void TellWhetherCardsAreInUse()
    {
        if (DataContext is DashboardsViewModel page)
        {
            page.AreCardsInUse = CardsScroll.IsPointerOver || CardsScroll.IsKeyboardFocusWithin;
        }
    }
}
