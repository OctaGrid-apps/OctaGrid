using Avalonia.Controls;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Dialogs;

[ViewFor(typeof(TextPromptViewModel))]
public partial class TextPromptView : UserControl
{
    public TextPromptView()
    {
        InitializeComponent();

        // The user opened the dialog to type: start in the box with the old name selected, ready to be replaced.
        Loaded += (_, _) =>
        {
            var input = this.FindControl<TextBox>("input");
            input?.Focus();
            input?.SelectAll();
        };
    }
}
