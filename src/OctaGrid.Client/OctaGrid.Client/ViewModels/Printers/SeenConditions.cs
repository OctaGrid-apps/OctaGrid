using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// Which of a printer's conditions the user has been shown. Kept apart from the printer's card, which is created again on
/// a refresh or a workspace switch. Used on the UI thread only.
/// </summary>
public sealed class SeenConditions
{
    // One entry per code, so it stays small. The whole condition is compared: its time tells one that came back from the one
    // seen, and the rest still tells a changed one when the agent could not set a time. The time is compared for equality
    // only, because the agent's clock can be set back.
    private readonly Dictionary<string, PrinterCondition> _seen = [with(StringComparer.Ordinal)];

    public void Add(PrinterCondition condition) => _seen[condition.Code] = condition;

    public bool Contains(PrinterCondition condition) =>
        _seen.TryGetValue(condition.Code, out var seen) && seen == condition;
}
