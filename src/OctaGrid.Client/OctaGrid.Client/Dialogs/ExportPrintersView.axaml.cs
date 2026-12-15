using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Dialogs;

[ViewFor(typeof(ExportPrintersViewModel))]
public partial class ExportPrintersView : UserControl
{
    public ExportPrintersView()
    {
        InitializeComponent();
    }
}
