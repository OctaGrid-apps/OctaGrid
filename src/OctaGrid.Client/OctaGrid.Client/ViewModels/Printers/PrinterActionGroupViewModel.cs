using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>The actions of one origin on a printer's Actions card, under a heading that says where they come from.</summary>
public sealed class PrinterActionGroupViewModel
{
    public PrinterActionGroupViewModel(PrinterActionSource source, IReadOnlyList<PrinterActionItemViewModel> items)
    {
        Source = source;
        Items = items;
    }

    public PrinterActionSource Source { get; }

    public string Title => Source switch
    {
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
}
