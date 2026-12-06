using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Dialogs;

[ViewFor(typeof(PrinterChoiceViewModel))]
public partial class PrinterChoiceView : UserControl
{
    public PrinterChoiceView()
    {
        InitializeComponent();
    }
}
