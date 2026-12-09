using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OctaGrid.Data.Models;

namespace OctaGrid.Data.Configurations;

internal sealed class PrintStartConfiguration : EntityConfiguration<PrintStart>
{
    protected override void ConfigureEntity(EntityTypeBuilder<PrintStart> builder)
    {
        builder.Property(s => s.FileName)
            .IsRequired()
            .HasMaxLength(PrintJob.MaxFileNameLength);

        builder.Property(s => s.Options)
            .HasConversion(StartOptionsConversion.Converter, StartOptionsConversion.Comparer);

        builder.Property(s => s.LibraryFileSha256)
            .HasMaxLength(64);

        builder.HasOne<Printer>()
            .WithMany()
            .HasForeignKey(s => s.PrinterId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<LibraryFile>()
            .WithMany()
            .HasForeignKey(s => s.LibraryFileId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.SetNull);

        // One per printer, so two starts recorded at once fail instead of leaving two to match.
        builder.HasIndex(s => s.PrinterId)
            .IsUnique();
    }
}
