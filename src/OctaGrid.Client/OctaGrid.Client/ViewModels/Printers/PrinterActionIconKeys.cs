using OctaGrid.Client.Icons;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>The Fluent icon a <see cref="PrinterActionDescriptor.Icon" /> name is drawn with.</summary>
public static class PrinterActionIconKeys
{
    /// <summary>Shown for an action without an icon, or with a name this app has no icon for.</summary>
    public const string Generic = "fluent:flash-20-regular";

    /// <summary>The icon for an action's icon name.</summary>
    public static string For(string? name)
    {
        // The name comes from a connector, so it is checked before it becomes part of a key: only a well-formed name can
        // reach the lookup, and the fixed set and suffix keep it inside the 20px regular Fluent icons.
        if (!PrinterActionRules.IsIconName(name))
        {
            return Generic;
        }

        var key = $"fluent:{name}-20-regular";
        return IconifyKeys.Contains(key) ? key : Generic;
    }
}
