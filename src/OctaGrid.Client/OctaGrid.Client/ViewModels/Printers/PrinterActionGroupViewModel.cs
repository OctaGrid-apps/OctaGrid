using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// The pinned actions on a printer's Actions card, or those of one origin under a heading that says where they come from.
/// </summary>
public sealed class PrinterActionGroupViewModel
{
    /// <param name="source">Where the actions come from; null for the pinned ones, which come from anywhere.</param>
    /// <param name="items">The actions, in the order they are shown.</param>
    public PrinterActionGroupViewModel(PrinterActionSource? source, IReadOnlyList<PrinterActionItemViewModel> items)
    {
        Source = source;
        Items = items;
    }

    public PrinterActionSource? Source { get; }

    /// <summary>The card the group is listed on, whose command its setup notice calls.</summary>
    public PrinterActionsViewModel? Owner { get; init; }

    public bool IsPinned => Source is null;

    public string Title => Source switch
    {
        null => "Pinned",
        PrinterActionSource.Discovered => "Macros",
        PrinterActionSource.UserDefined => "Custom",
        _ => "Printer",
    };

    public IReadOnlyList<PrinterActionItemViewModel> Items { get; }

    /// <summary>One line for the actions of the group that need setup, in place of a warning on each; null when none do.</summary>
    public string? SetupNotice
    {
        get
        {
            var count = Items.Count(i => i.NeedsSetup && !i.IsHidden);
            var noun = Source == PrinterActionSource.Discovered ? "macro" : "action";
            return count switch
            {
                0 => null,
                1 => $"1 {noun} needs setup before it can run.",
                _ => $"{count} {noun}s need setup before they can run.",
            };
        }
    }

    public bool HasSetupNotice => SetupNotice is not null;

    /// <summary>Whether this user may hide the actions the setup notice counts.</summary>
    public bool CanHideUnset => Items.Any(i => i.NeedsSetup && i.CanHide);

    /// <summary>Says that the dashboard card does not show every pinned action; null while it does.</summary>
    public string? PinnedNotice =>
        IsPinned && Items.Count(i => !i.IsHidden) > PrinterActionsViewModel.MaxDashboardActions
            ? $"The dashboard shows the first {PrinterActionsViewModel.MaxDashboardActions}."
            : null;

    public bool HasPinnedNotice => PinnedNotice is not null;
}
