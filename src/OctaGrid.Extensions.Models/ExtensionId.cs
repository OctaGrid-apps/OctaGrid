using System.Text.RegularExpressions;

namespace OctaGrid.Extensions.Models;

/// <summary>
/// Rules for extension ids. An id is <c>publisher.name</c>: two lowercase segments of letters,
/// digits and single hyphens, for example <c>octagrid.moonraker</c> or <c>acme.prusa-link</c>.
/// Ids never change once published. A connector uses the id of the extension that provides it
/// (<c>ConnectorDescriptor.Id</c> equals the manifest id), so this one rule covers both.
/// </summary>
public static partial class ExtensionId
{
    /// <summary>The longest id allowed, in characters.</summary>
    public const int MaxLength = 100;

    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*\.[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    /// <summary>Whether <paramref name="id"/> follows the rules above.</summary>
    /// <param name="id">The id to check; null and empty are invalid.</param>
    /// <returns>True when the id is at most <see cref="MaxLength"/> characters and has the <c>publisher.name</c> form.</returns>
    public static bool IsValid(string? id) =>
        id is { Length: > 0 and <= MaxLength } && Pattern().IsMatch(id);
}
