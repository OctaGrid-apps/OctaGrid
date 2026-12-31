using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OctaGrid.Data.Models;

namespace OctaGrid.Data.Configurations;

internal sealed class PlaceConfiguration : EntityConfiguration<Place>
{
    protected override void ConfigureEntity(EntityTypeBuilder<Place> builder)
    {
        builder.Property(p => p.Name)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(p => p.NormalizedName)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(p => p.Kind)
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.HasOne<Workspace>()
            .WithMany()
            .HasForeignKey(p => p.WorkspaceId)
            .IsRequired();

        builder.HasIndex(p => new { p.WorkspaceId, p.NormalizedName })
            .IsUnique();
    }
}
