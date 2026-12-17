namespace OctaGrid.Client.ViewModels;

/// <summary>An action dropped on another of its group: it goes just before <see cref="Target" />, or just after it.</summary>
public sealed record PrinterActionDrop(PrinterActionItemViewModel Action, PrinterActionItemViewModel Target, bool After);
