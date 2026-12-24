using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Printers;

/// <summary>
/// What users pinned and unpinned of a printer's actions. The actions its connector pins by default
/// (<see cref="PrinterActionDescriptor.IsPinnedByDefault"/>) are pinned too unless they are in <see cref="Unpinned"/>.
/// </summary>
public sealed record PrinterActionPins
{
    /// <summary>
    /// The version of the printer the pins were read from. Saving replaces all pins, so it is refused when the printer has
    /// been changed since.
    /// </summary>
    public required long PrinterVersion { get; init; }

    /// <summary>The ids of the pinned actions, in the order users put them. They may name actions the printer does not offer now.</summary>
    public IReadOnlyList<string> Pinned { get; init; } = [];

    /// <summary>The ids of actions pinned by default that users unpinned.</summary>
    public IReadOnlyList<string> Unpinned { get; init; } = [];

    /// <summary>The actions that are pinned: the ones users pinned, then the connector's defaults they left alone.</summary>
    /// <param name="offered">The actions the printer offers now.</param>
    /// <returns>The ids, first to last.</returns>
    public IReadOnlyList<string> Resolve(IEnumerable<PrinterActionDescriptor> offered)
    {
        ArgumentNullException.ThrowIfNull(offered);
        var defaults = offered.Where(a => a.IsPinnedByDefault).Select(a => a.Id).Except(Unpinned, StringComparer.Ordinal);
        return Pinned.Union(defaults, StringComparer.Ordinal).ToList();
    }

    /// <summary>The problems with these pins; empty when they may be saved.</summary>
    /// <returns>The error messages.</returns>
    public IReadOnlyList<string> Validate()
    {
        if (Pinned is null || Unpinned is null || !Pinned.Concat(Unpinned).All(PrinterActionOverrideRules.IsActionId))
        {
            return [$"An action id has 1 to {PrinterActionRules.MaxIdLength} characters."];
        }

        return Pinned.Concat(Unpinned).Distinct(StringComparer.Ordinal).Count() == Pinned.Count + Unpinned.Count
            ? []
            : ["An action can be pinned or unpinned only once."];
    }
}
