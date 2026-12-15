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
}
