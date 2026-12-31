using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OctaGrid.Data.Models;

namespace OctaGrid.Data.Configurations;

internal sealed class PlaceRowConfiguration : EntityConfiguration<PlaceRow>
{
    protected override void ConfigureEntity(EntityTypeBuilder<PlaceRow> builder)
    {
        builder.HasOne<Place>()
            .WithMany(p => p.Rows)
            .HasForeignKey(r => r.PlaceId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
    }
}
