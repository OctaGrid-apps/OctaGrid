using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Views;

[ViewFor(typeof(PrinterListViewModel))]
public partial class PrinterListView : ContentPage
{
    private static readonly FilePickerFileType ProfileFiles = new("OctaGrid printers") { Patterns = ["*.json"] };

    public PrinterListView()
    {
        InitializeComponent();
        // The owner of the page supplies its view model (see NavigationRailItem.PageDataContext).
        Loaded += async (_, _) =>
        {
            if (DataContext is PrinterListViewModel viewModel)
            {
                await viewModel.LoadDataCommand.ExecuteAsync(null);
            }
        };
    }

    // async void: event handlers. The commands report their own failures, so nothing escapes. The pickers need the
    // window, so they are opened here and handed to the view model.
    private async void Export_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PrinterListViewModel viewModel || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        await viewModel.ExportPrintersCommand.ExecuteAsync(async suggestedName =>
        {
            var target = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export printers",
                SuggestedFileName = suggestedName,
                DefaultExtension = "json",
                FileTypeChoices = [ProfileFiles],
                ShowOverwritePrompt = true,
            });
            return target is null ? null : new FileSaveTarget(target.OpenWriteAsync, target.DeleteAsync);
        });
    }

    private async void Import_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PrinterListViewModel viewModel || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        await viewModel.ImportPrintersCommand.ExecuteAsync(async () =>
        {
            var picked = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import printers",
                AllowMultiple = false,
                FileTypeFilter = [ProfileFiles, FilePickerFileTypes.All],
            });
            return picked.Count == 0 ? null : await picked[0].OpenReadAsync();
        });
    }
}
