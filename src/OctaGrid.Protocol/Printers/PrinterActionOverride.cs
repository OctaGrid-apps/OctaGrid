using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Printers;

/// <summary>
/// What users changed about one of a printer's actions, its connector's or a macro the connector found. Every value
/// is optional: null keeps what the connector says. The agent applies it before it lists the action and before it
/// checks a run, so a changed danger decides who may run the action and changed states decide when it may run.
/// </summary>
/// <param name="ActionId">The id under which the printer offers the action (<see cref="PrinterActionDescriptor.Id"/>).</param>
public sealed record PrinterActionOverride(string ActionId)
{
    /// <summary>The name shown instead of the connector's; null keeps it.</summary>
    public string? Name { get; init; }

    /// <summary>What the action does, shown instead of the connector's description; null keeps it.</summary>
    public string? Description { get; init; }

    /// <summary>A Fluent icon name (see <see cref="PrinterActionDescriptor.Icon"/>); null keeps the connector's.</summary>
    public string? Icon { get; init; }

    /// <summary>An accent colour as six hex digits (see <see cref="PrinterActionDescriptor.Color"/>); null keeps the connector's.</summary>
    public string? Color { get; init; }

    /// <summary>
    /// How dangerous the action counts as, which decides who may run it and whether it is confirmed; null keeps the
    /// connector's. Any level may be set: lowering it is the choice of the user who sets it.
    /// </summary>
    public PrinterActionDanger? Danger { get; init; }

    /// <summary>
    /// The printer states in which the action may run; null keeps the connector's. An empty list cannot be saved, but it is
    /// what an agent reads when it knows none of the chosen states: the action then runs in none.
    /// </summary>
    [JsonConverter(typeof(WireEnumListConverter<UniversalPrinterState>))]
    public IReadOnlyList<UniversalPrinterState>? AvailableStates { get; init; }

    /// <summary>
    /// The action's <see cref="PrinterActionDescriptor.Revision"/> when the change was made; null when it had none. Once
    /// the printer offers the action with another revision, the change's <see cref="Danger"/> and
    /// <see cref="AvailableStates"/> no longer apply (<see cref="PrinterActionOverrideRules.IsOutdated"/>): they were
    /// chosen for code that changed. Its look still does.
    /// </summary>
    public string? Revision { get; init; }
}
