using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Dialogs;

[ViewFor(typeof(FolderChoiceViewModel))]
public partial class FolderChoiceView : UserControl
{
    public FolderChoiceView()
    {
        InitializeComponent();
    }
}
