using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OctaGrid.Data.Models;

namespace OctaGrid.Data.Configurations;

internal sealed class PrintPictureConfiguration : EntityConfiguration<PrintPicture>
{
    protected override void ConfigureEntity(EntityTypeBuilder<PrintPicture> builder)
    {
        builder.Property(p => p.WorkspaceId)
            .IsRequired();

        builder.Property(p => p.SourceSha256)
            .IsRequired()
            .HasMaxLength(PrintPicture.Sha256Length);

        builder.Property(p => p.ContentType)
            .IsRequired()
            .HasMaxLength(100);

        // One picture per source in a workspace, so two captures of the same plate at once fail instead of storing two.
        // Per workspace, so no workspace ever shows another's image.
        builder.HasIndex(p => new { p.WorkspaceId, p.SourceSha256 })
            .IsUnique();
    }
}
