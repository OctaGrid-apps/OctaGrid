namespace OctaGrid.Client.Models;

/// <summary>The orders the dashboard's cards can be shown in. Saved in the settings by name.</summary>
public enum DashboardSortOrder
{
    Name,

    /// <summary>The printers that wait for someone first, then those that finished, then those that print.</summary>
    NeedsAttention,

    /// <summary>The printers that finished first, then those that print, the one that finishes next first.</summary>
    TimeLeft,
}
