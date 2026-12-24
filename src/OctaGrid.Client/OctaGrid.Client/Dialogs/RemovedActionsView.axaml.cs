using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Dialogs;

[ViewFor(typeof(RemovedActionsViewModel))]
public partial class RemovedActionsView : UserControl
{
    public RemovedActionsView()
    {
        InitializeComponent();
    }
}
