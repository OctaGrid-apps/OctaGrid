using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OctaGrid.Data.Models;

namespace OctaGrid.Data.Configurations;

internal sealed class PrintJobConfiguration : EntityConfiguration<PrintJob>
{
    protected override void ConfigureEntity(EntityTypeBuilder<PrintJob> builder)
    {
        builder.Property(j => j.WorkspaceId)
            .IsRequired();

        builder.Property(j => j.PrinterName)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(j => j.FileName)
            .HasMaxLength(PrintJob.MaxFileNameLength);

        builder.Property(j => j.PrinterFileName)
            .HasMaxLength(PrintJob.MaxFileNameLength);

        builder.Property(j => j.StartedAt)
            .IsRequired();

        builder.Property(j => j.Outcome)
            .HasConversion<string>()
            .HasMaxLength(32);

        builder.Property(j => j.PausedFor)
            .HasConversion<long>();

        // Mapped as the ticks themselves, not through a converter, so statistics can sum them in the database.
        builder.Ignore(j => j.PrintDuration);
        builder.Property<long?>(PrintJob.PrintDurationTicks)
            .HasColumnName(nameof(PrintJob.PrintDuration));

        builder.Property(j => j.FailureMessage)
            .HasMaxLength(PrintJob.MaxFailureMessageLength);

        builder.Property(j => j.PlannedDuration)
            .HasConversion<long?>();

        builder.Property(j => j.MaterialType)
            .HasMaxLength(PrintJob.MaxMaterialTypeLength);

        builder.Ignore(j => j.Colors);
        builder.Property<string?>(PrintJob.ColorsField)
            .HasColumnName(nameof(PrintJob.Colors))
            .HasMaxLength(PrintJob.MaxColors * 7);

        builder.Property(j => j.StartOptions)
            .HasConversion(StartOptionsConversion.Converter, StartOptionsConversion.Comparer);

        builder.Property(j => j.LibraryFileSha256)
            .HasMaxLength(64);

        builder.Ignore(j => j.IsRunning);

        // By id only, as between aggregates. The history outlives the printer: deleting it only clears the id.
        builder.HasOne<Printer>()
            .WithMany()
            .HasForeignKey(j => j.PrinterId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne<LibraryFile>()
            .WithMany()
            .HasForeignKey(j => j.LibraryFileId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne<PrintPicture>()
            .WithMany()
            .HasForeignKey(j => j.PictureId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.SetNull);

        // Finding the running job of a printer.
        builder.HasIndex(j => new { j.PrinterId, j.Outcome });

        // At most one running job per printer, so two writers that both saw none fail instead of starting two.
        // The filter is standard SQL, which SQLite and PostgreSQL both take.
        builder.HasIndex(j => j.PrinterId)
            .HasDatabaseName("IX_PrintJobs_RunningPerPrinter")
            .IsUnique()
            .HasFilter("\"Outcome\" IS NULL");

        builder.HasIndex(j => j.WorkspaceId);
    }
}
