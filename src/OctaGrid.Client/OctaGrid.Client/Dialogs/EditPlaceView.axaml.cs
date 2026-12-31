using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Dialogs;

[ViewFor(typeof(EditPlaceViewModel))]
public partial class EditPlaceView : UserControl
{
    public EditPlaceView()
    {
        InitializeComponent();
    }
}
