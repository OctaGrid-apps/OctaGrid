using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Controls;

/// <summary>
/// One file on a printer as a row with its own Print, Download and Delete commands, for the printer page's Files tab. The
/// save picker of Download needs the window, so it is opened here; <see cref="PrinterFileRowViewModel"/> does the rest.
/// </summary>
public partial class PrinterFileRow : UserControl
{
    public PrinterFileRow()
    {
        InitializeComponent();
    }

    // async void: an event handler. The command reports its own failures, so nothing escapes.
    private async void Download_Click(object? sender, RoutedEventArgs e)
    {
        // The item is off while a download runs, but a right-click menu opened before it started is not refreshed.
        if (DataContext is not PrinterFileRowViewModel row || row.DownloadCommand.IsRunning || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        var target = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Download",
            SuggestedFileName = Path.GetFileName(row.File.Metadata.FileName),
            ShowOverwritePrompt = true,
        });
        if (target is not null && !row.DownloadCommand.IsRunning)
        {
            await row.DownloadCommand.ExecuteAsync(new FileSaveTarget(target.OpenWriteAsync, target.DeleteAsync));
        }
    }
}
