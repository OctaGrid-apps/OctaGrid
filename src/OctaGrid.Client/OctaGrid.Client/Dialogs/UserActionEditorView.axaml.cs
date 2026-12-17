using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Dialogs;

[ViewFor(typeof(UserActionEditorViewModel))]
public partial class UserActionEditorView : UserControl
{
    public UserActionEditorView()
    {
        InitializeComponent();
    }
}
