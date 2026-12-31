using OctaGrid.Protocol.Places;

namespace OctaGrid.Client.ViewModels;

/// <summary>What the kinds of place are called.</summary>
internal static class PlaceText
{
    public static string RowName(PlaceKind kind) => kind == PlaceKind.Rack ? "Shelf" : "Row";
}
