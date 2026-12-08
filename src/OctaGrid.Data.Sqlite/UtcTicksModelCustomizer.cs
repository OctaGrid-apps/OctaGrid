using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace OctaGrid.Data.Sqlite;

/// <summary>
/// Stores every <see cref="DateTimeOffset"/> of the model as a 64-bit count of UTC ticks.
/// </summary>
/// <remarks>
/// The SQLite provider keeps <see cref="DateTimeOffset"/> as text and cannot translate comparisons, ordering or
/// aggregates on it, so a time-range filter would fail or run in memory. UTC ticks are an integer that compares as
/// the instant, whatever offset a value or a query parameter carries. EF's <c>DateTimeOffsetToBinaryConverter</c>
/// is not used: it encodes the local clock ticks (values with different offsets order by wall clock, not by
/// instant) and truncates to 0.1 ms. The offset is dropped; values read back are UTC.
/// Applied here, not in <see cref="OctaGridContext"/>, so other providers keep their native type.
/// </remarks>
internal sealed class UtcTicksModelCustomizer : RelationalModelCustomizer
{
    private static readonly ValueConverter<DateTimeOffset, long> UtcTicks = new(
        v => v.UtcTicks,
        v => new DateTimeOffset(v, TimeSpan.Zero));

    public UtcTicksModelCustomizer(ModelCustomizerDependencies dependencies)
        : base(dependencies)
    {
    }

    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        base.Customize(modelBuilder, context);

        var properties = modelBuilder.Model.GetEntityTypes()
            .SelectMany(t => t.GetDeclaredProperties())
            .Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(DateTimeOffset)
                && p.GetValueConverter() is null);

        foreach (var property in properties)
        {
            property.SetValueConverter(UtcTicks);
        }
    }
}
