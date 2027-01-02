using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Dialogs;

[ViewFor(typeof(EditFilamentViewModel))]
public partial class EditFilamentView : UserControl
{
    public EditFilamentView()
    {
        InitializeComponent();
    }
}
