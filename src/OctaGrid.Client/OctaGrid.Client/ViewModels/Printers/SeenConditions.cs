using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// Which of a printer's conditions the user has been shown. Kept apart from the printer's card, which is created again on
/// a refresh or a workspace switch. Used on the UI thread only.
/// </summary>
public sealed class SeenConditions
{
    // One entry per code, so it stays small. The time tells a condition that came back or changed from the one seen; it is
    // compared for equality only, because the agent's clock can be set back.
    private readonly Dictionary<string, DateTimeOffset?> _since = new(StringComparer.Ordinal);

    public void Add(PrinterCondition condition) => _since[condition.Code] = condition.Since;

    public bool Contains(PrinterCondition condition) =>
        _since.TryGetValue(condition.Code, out var since) && since == condition.Since;
}
