using CommunityToolkit.Mvvm.Input;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.ViewModels;

public partial class EditAgentViewModel : ViewModelBase, IDialogParticipant<Agent>, IDismissibleDialog
{
    private readonly string _initialName;

    public EditAgentViewModel(AgentViewModel agent)
    {
        Item = agent;
        _initialName = Item.Name ?? string.Empty;
    }

    public AgentViewModel Item { get; }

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
            this.ReturnResultFromOverlayDialog(Item.ToAgent());
        }
    }
}
