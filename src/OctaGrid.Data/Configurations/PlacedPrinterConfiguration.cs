using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OctaGrid.Data.Models;

namespace OctaGrid.Data.Configurations;

internal sealed class PlacedPrinterConfiguration : EntityConfiguration<PlacedPrinter>
{
    protected override void ConfigureEntity(EntityTypeBuilder<PlacedPrinter> builder)
    {
        builder.HasOne<Place>()
            .WithMany(p => p.Printers)
            .HasForeignKey(p => p.PlaceId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<PlaceRow>()
            .WithMany()
            .HasForeignKey(p => p.RowId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Printer>()
            .WithMany()
            .HasForeignKey(p => p.PrinterId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        // A printer stands in one position of one place, also when two people put it somewhere at the same time.
        builder.HasIndex(p => p.PrinterId)
            .IsUnique();

        builder.HasIndex(p => new { p.RowId, p.Position })
            .IsUnique();
    }
}
