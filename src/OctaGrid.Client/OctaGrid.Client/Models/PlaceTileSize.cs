namespace OctaGrid.Client.Models;

/// <summary>How much each printer shows in the Places view of the dashboard.</summary>
public enum PlaceTileSize
{
    /// <summary>The picture and the temperatures as well.</summary>
    Comfortable,

    /// <summary>Only the name, state, progress and time left, so that a whole farm fits.</summary>
    Compact,
}
