using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Dialogs;

[ViewFor(typeof(PrinterActionRunViewModel))]
public partial class PrinterActionRunView : UserControl
{
    public PrinterActionRunView()
    {
        InitializeComponent();
    }
}
