using System.Globalization;

namespace OctaGrid.Application.Services;

/// <summary>
/// Where a page of print history ends: the start and id of its last job, in the order the history is read (newest
/// start first, then id). The next page starts after it rather than at an offset, so jobs that start later do not
/// shift it.
/// </summary>
internal readonly record struct PrintHistoryCursor(DateTimeOffset StartedAt, Guid Id)
{
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{StartedAt.UtcTicks}.{Id:N}");

    public static bool TryParse(string value, out PrintHistoryCursor cursor)
    {
        cursor = default;
        var parts = value.Split('.');
        if (parts.Length != 2 ||
            !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
            ticks > DateTimeOffset.MaxValue.UtcTicks ||
            !Guid.TryParseExact(parts[1], "N", out var id))
        {
            return false;
        }

        cursor = new PrintHistoryCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
        return true;
    }
}
