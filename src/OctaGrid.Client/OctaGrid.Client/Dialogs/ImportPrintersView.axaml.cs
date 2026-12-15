using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Dialogs;

[ViewFor(typeof(ImportPrintersViewModel))]
public partial class ImportPrintersView : UserControl
{
    public ImportPrintersView()
    {
        InitializeComponent();
    }
}
