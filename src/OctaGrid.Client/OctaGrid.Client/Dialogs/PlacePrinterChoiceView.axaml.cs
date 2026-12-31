using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Dialogs;

[ViewFor(typeof(PlacePrinterChoiceViewModel))]
public partial class PlacePrinterChoiceView : UserControl
{
    public PlacePrinterChoiceView()
    {
        InitializeComponent();
    }
}
