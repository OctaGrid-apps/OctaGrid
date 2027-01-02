using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace OctaGrid.Client.Controls;

/// <summary>The settings of receiving files from slicers.</summary>
public partial class SlicerSettingsPanel : UserControl
{
    public SlicerSettingsPanel()
    {
        InitializeComponent();
    }

    // Putting text on the clipboard needs the window, so it is done here and not in the view model.
    private async void CopyButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string { Length: > 0 } text } || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
        }
        catch (Exception ex)
        {
            // The clipboard can be held by another program for a moment; nothing is lost by trying again.
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }
}
