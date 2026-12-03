using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Views;

[ViewFor(typeof(StartupViewModel))]
public partial class StartupView : UserControl
{
    public StartupView()
    {
        InitializeComponent();
    }
}
