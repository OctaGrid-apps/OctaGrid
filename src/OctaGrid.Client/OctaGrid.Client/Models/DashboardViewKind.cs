namespace OctaGrid.Client.Models;

/// <summary>How the dashboard shows the printers.</summary>
public enum DashboardViewKind
{
    /// <summary>A card for each enabled printer that matches the filters.</summary>
    Cards,

    /// <summary>Every printer where it stands, on its table, floor or rack.</summary>
    Places,
}
