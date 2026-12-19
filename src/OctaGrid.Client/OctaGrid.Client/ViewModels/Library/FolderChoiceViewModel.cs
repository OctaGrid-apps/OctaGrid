using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.ViewModels;

/// <summary>A folder offered as a destination, named by its path.</summary>
public sealed record LibraryFolderChoice(Guid FolderId, string Path);

/// <summary>Asks which folder to move something to.</summary>
public partial class FolderChoiceViewModel : ViewModelBase, IDialogParticipant<LibraryFolderChoice>, IDismissibleDialog
{
    public FolderChoiceViewModel(IReadOnlyList<LibraryFolderChoice> folders)
    {
        Folders = folders;
        Selected = folders.Count > 0 ? folders[0] : null;
    }

    public IReadOnlyList<LibraryFolderChoice> Folders { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial LibraryFolderChoice? Selected { get; set; }

    private bool CanConfirm() => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => this.ReturnResultFromOverlayDialog(Selected);

    [RelayCommand]
    private void Cancel() => this.ReturnResultFromOverlayDialog(null);

    void IDismissibleDialog.Dismiss() => Cancel();
}
