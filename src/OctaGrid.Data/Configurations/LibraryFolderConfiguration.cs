using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OctaGrid.Data.Models;

namespace OctaGrid.Data.Configurations;

internal sealed class LibraryFolderConfiguration : EntityConfiguration<LibraryFolder>
{
    protected override void ConfigureEntity(EntityTypeBuilder<LibraryFolder> builder)
    {
        builder.Property(f => f.Name)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(f => f.NormalizedName)
            .IsRequired()
            .HasMaxLength(100);

        builder.Ignore(f => f.IsRoot);

        builder.HasOne<Library>()
            .WithMany(l => l.Folders)
            .HasForeignKey(f => f.LibraryId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<LibraryFolder>()
            .WithMany()
            .HasForeignKey(f => f.ParentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(f => new { f.ParentId, f.NormalizedName })
            .IsUnique();
    }
}
