using CommunityToolkit.Mvvm.Input;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.ViewModels;

public partial class EditWorkspaceViewModel : ViewModelBase, IDialogParticipant<Workspace>, IDismissibleDialog
{
    private readonly string _initialName;

    public EditWorkspaceViewModel(WorkspaceViewModel workspace)
    {
        Item = workspace;
        _initialName = Item.Name ?? string.Empty;
    }

    public WorkspaceViewModel Item { get; }

    [RelayCommand]
    private void Cancel()
    {
        this.ReturnResultFromOverlayDialog(null);
    }

    bool IDismissibleDialog.HasUnsavedChanges => (Item.Name ?? string.Empty) != _initialName;

    void IDismissibleDialog.Dismiss() => Cancel();

    [RelayCommand]
    private void Confirm()
    {
        Item.Validate();
        if (!Item.HasErrors)
        {
            this.ReturnResultFromOverlayDialog(Item.ToWorkspace());
        }
    }
}
