using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OctaGrid.Data.Models;

namespace OctaGrid.Data.Configurations;

internal sealed class LibraryFileCopyConfiguration : EntityConfiguration<LibraryFileCopy>
{
    protected override void ConfigureEntity(EntityTypeBuilder<LibraryFileCopy> builder)
    {
        builder.Property(c => c.FileName)
            .IsRequired()
            .HasMaxLength(PrintJob.MaxFileNameLength);

        builder.Property(c => c.Sha256)
            .IsRequired()
            .HasMaxLength(64);

        // A copy says nothing once its printer or its library file is gone.
        builder.HasOne<Printer>()
            .WithMany()
            .HasForeignKey(c => c.PrinterId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<LibraryFile>()
            .WithMany()
            .HasForeignKey(c => c.LibraryFileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(c => new { c.PrinterId, c.FileName })
            .IsUnique();
    }
}
