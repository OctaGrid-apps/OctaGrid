using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Views;

public partial class PrintHistoryView : ContentPage
{
    public PrintHistoryView()
    {
        InitializeComponent();

        // The owner of the page supplies its view model (see NavigationRailItem.PageDataContext). Read again each time
        // the page is shown, as it may have been filtered to a printer meanwhile.
        Loaded += async (_, _) =>
        {
            if (DataContext is PrintHistoryViewModel viewModel)
            {
                await viewModel.LoadDataCommand.ExecuteAsync(null);
            }
        };
    }
}
