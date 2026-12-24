using CommunityToolkit.Mvvm.Input;
using OctaGrid.Client.Services;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// Lists the actions a printer no longer offers with what is saved about each, and asks whether to clear it. The result
/// is true when the user confirms.
/// </summary>
public partial class RemovedActionsViewModel : ViewModelBase, IDialogParticipant<bool>, IDismissibleDialog
{
    public RemovedActionsViewModel(IReadOnlyList<MissingPrinterAction> actions)
    {
        Actions = actions.Select(a => new RemovedActionItem(a)).ToList();
    }

    public IReadOnlyList<RemovedActionItem> Actions { get; }

    [RelayCommand]
    private void Clear() => this.ReturnResultFromOverlayDialog(true);

    [RelayCommand]
    private void Cancel() => this.ReturnResultFromOverlayDialog(false);

    void IDismissibleDialog.Dismiss() => Cancel();
}

/// <summary>One removed action in <see cref="RemovedActionsViewModel"/>.</summary>
public sealed class RemovedActionItem
{
    public RemovedActionItem(MissingPrinterAction action)
    {
        Id = action.ActionId;
        Name = action.Name ?? action.ActionId;
        HasOwnName = action.Name is not null;
        var saved = string.Join(", ", SavedParts(action));
        Saved = saved.Length > 0 ? char.ToUpperInvariant(saved[0]) + saved[1..] : saved;
    }

    public string Id { get; }

    /// <summary>The name users gave it, or its id when they gave none.</summary>
    public string Name { get; }

    /// <summary>Users named it, so its id is shown too.</summary>
    public bool HasOwnName { get; }

    /// <summary>What is saved about it, such as "Customized, hidden".</summary>
    public string Saved { get; }

    private static IEnumerable<string> SavedParts(MissingPrinterAction action)
    {
        if (action.IsCustomized)
        {
            yield return "customized";
        }

        if (action.IsHidden)
        {
            yield return "hidden";
        }

        if (action.IsPinned)
        {
            yield return "pinned";
        }

        if (action.IsUnpinned)
        {
            yield return "unpinned";
        }

        if (action.IsOrdered)
        {
            yield return "place in the order";
        }
    }
}
