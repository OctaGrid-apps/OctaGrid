using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Printers;

/// <summary>The actions a printer offers now, with what is saved about how they are shown.</summary>
/// <param name="Actions">The actions, with the state of each toggle. Changes users made to them are already applied.</param>
/// <param name="Preferences">What users pinned, hid and changed.</param>
public sealed record OfferedPrinterActions(IReadOnlyList<PrinterActionDescriptor> Actions, PrinterActionPreferences Preferences);
