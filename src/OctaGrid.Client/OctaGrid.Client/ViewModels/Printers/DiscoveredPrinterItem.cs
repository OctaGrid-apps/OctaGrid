using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>A printer found on the network, as the Add printer dialog lists it.</summary>
public sealed class DiscoveredPrinterItem
{
    /// <param name="addedAs">The name of the saved printer it already is, or null.</param>
    public DiscoveredPrinterItem(DiscoveredPrinter printer, string? connectorName, string? addedAs = null)
    {
        Printer = printer;
        Detail = string.Join(" · ", new[] { printer.Model, printer.Address, connectorName }.Where(s => !string.IsNullOrWhiteSpace(s)));
        AddedNote = addedAs is null ? null : $"Already added as {addedAs}";
    }

    public DiscoveredPrinter Printer { get; }

    public string Name => Printer.Name;

    public string Detail { get; }

    public string? AddedNote { get; }

    public bool IsAdded => AddedNote is not null;
}
