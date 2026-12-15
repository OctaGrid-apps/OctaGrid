using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Dialogs;

[ViewFor(typeof(PrinterActionCustomizeViewModel))]
public partial class PrinterActionCustomizeView : UserControl
{
    public PrinterActionCustomizeView()
    {
        InitializeComponent();
    }
}
