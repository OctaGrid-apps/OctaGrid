namespace OctaGrid.Protocol.Places;

/// <summary>How large places may be. The backend refuses more.</summary>
public static class PlaceLimits
{
    /// <summary>The longest name of a place, in characters.</summary>
    public const int MaxNameLength = 100;

    /// <summary>The most places in a workspace.</summary>
    public const int MaxPlaces = 200;

    /// <summary>The most rows in a place.</summary>
    public const int MaxRows = 20;

    /// <summary>The most positions in a row.</summary>
    public const int MaxPositions = 50;
}
