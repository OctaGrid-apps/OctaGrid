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
            .HasMaxLength(512);

        builder.Property(j => j.StartedAt)
            .IsRequired();

        builder.Property(j => j.Outcome)
            .HasConversion<string>()
            .HasMaxLength(32);

        // As ticks, so statistics can add them up in the database on every provider.
        builder.Property(j => j.PausedFor)
            .HasConversion<long>();

        builder.Property(j => j.PrintDuration)
            .HasConversion<long?>();

        builder.Property(j => j.FailureMessage)
            .HasMaxLength(PrintJob.MaxFailureMessageLength);

        builder.Ignore(j => j.IsRunning);

        // By id only, as between aggregates. The history outlives the printer: deleting it only clears the id.
        builder.HasOne<Printer>()
            .WithMany()
            .HasForeignKey(j => j.PrinterId)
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
