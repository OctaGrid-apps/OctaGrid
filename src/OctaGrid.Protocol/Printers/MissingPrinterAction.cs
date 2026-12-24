namespace OctaGrid.Protocol.Printers;

/// <summary>
/// An action the printer no longer offers (a renamed or removed macro) for which something is still saved. The printer
/// left it out of a complete list while it was online, so it is not merely unlisted because the printer is off.
/// </summary>
/// <param name="ActionId">The id under which the printer offered the action.</param>
public sealed record MissingPrinterAction(string ActionId)
{
    /// <summary>The name users gave the action; null when they did not rename it.</summary>
    public string? Name { get; init; }

    /// <summary>Whether users changed how the action looks, its danger or its states.</summary>
    public bool IsCustomized { get; init; }

    /// <summary>Whether the action is hidden.</summary>
    public bool IsHidden { get; init; }

    /// <summary>Whether users pinned the action.</summary>
    public bool IsPinned { get; init; }

    /// <summary>Whether users unpinned the action, which its connector pinned by default.</summary>
    public bool IsUnpinned { get; init; }

    /// <summary>Whether the action has a place in the order users put the actions in.</summary>
    public bool IsOrdered { get; init; }
}
