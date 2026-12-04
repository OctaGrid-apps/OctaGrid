namespace OctaGrid.PrintFiles;

/// <summary>Colours as slicers and printers write them.</summary>
public static class HexColor
{
    /// <summary>
    /// The RRGGBB part of a colour in upper case: Bambu printers report RRGGBBAA, Bambu Studio writes #RRGGBB.
    /// Null when it is not a hex colour.
    /// </summary>
    public static string? Normalize(string? color)
    {
        var hex = color?.Trim().TrimStart('#');
        if (hex is null || hex.Length < 6 || !hex[..6].All(char.IsAsciiHexDigit))
        {
            return null;
        }

        return hex[..6].ToUpperInvariant();
    }
}
