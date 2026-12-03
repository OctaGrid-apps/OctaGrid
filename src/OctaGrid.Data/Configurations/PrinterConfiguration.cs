using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OctaGrid.Data.Models;

namespace OctaGrid.Data.Configurations;

internal sealed class PrinterConfiguration : EntityConfiguration<Printer>
{
    protected override void ConfigureEntity(EntityTypeBuilder<Printer> builder)
    {
        builder.Property(u => u.Name)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(u => u.ReportedModel)
            .HasMaxLength(256);

        builder.Property(u => u.Enabled)
            .HasDefaultValue(false)
            .IsRequired();

        builder.Property(u => u.ConnectorId)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(u => u.Settings)
            .IsRequired()
            .HasConversion(DictionaryJson.Converter, DictionaryJson.Comparer);

        // Part of the printer, loaded with it. Saving a new state leaves the printer's version alone.
        builder.OwnsOne(p => p.Status, status =>
        {
            status.ToTable("PrinterStatus");
            status.WithOwner().HasForeignKey(s => s.PrinterId);
            status.HasKey(s => s.PrinterId);

            // Null until the agent reports a state.
            status.Property(s => s.State)
                .HasConversion<string>()
                .HasMaxLength(50);
        });

        // Workspace and agent by id only, as between aggregates.
        builder.HasOne<Workspace>()
            .WithMany()
            .HasForeignKey(s => s.WorkspaceId)
            .IsRequired();

        // Removing an agent keeps its printers (with their settings and secrets); they wait for another agent.
        builder.HasOne<Agent>()
            .WithMany()
            .HasForeignKey(p => p.AgentId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
