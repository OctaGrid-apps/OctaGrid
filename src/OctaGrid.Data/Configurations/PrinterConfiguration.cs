using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;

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

            status.Ignore(s => s.MissingActions);
            status.Property<List<PrinterActionAbsence>>("_missingActions")
                .HasColumnName(nameof(PrinterStatus.MissingActions))
                .IsRequired()
                .HasConversion(ListJson<PrinterActionAbsence>.Converter, ListJson<PrinterActionAbsence>.Comparer);
        });

        // Part of the printer, changed only through it; listed in their own order.
        builder.Navigation(p => p.UserActions).HasField("_userActions");
        builder.OwnsMany(p => p.UserActions, action =>
        {
            action.ToTable("PrinterUserActions");
            action.WithOwner().HasForeignKey("PrinterId");
            action.HasKey(a => a.Id);
            action.Property(a => a.Id).ValueGeneratedNever();
            action.Property(a => a.Name).IsRequired().HasMaxLength(64);
            action.Property(a => a.Description).HasMaxLength(256);
            action.Property(a => a.Icon).HasMaxLength(64);
            action.Property(a => a.Color).HasMaxLength(6);
            action.Property(a => a.Gcode).IsRequired().HasMaxLength(4096);
            action.Property(a => a.Danger).HasConversion<string>().HasMaxLength(20);
            action.Property(a => a.AvailableStates)
                .IsRequired()
                .HasConversion(ListJson<UniversalPrinterState>.Converter, ListJson<UniversalPrinterState>.Comparer);
            action.Property(a => a.Parameters)
                .IsRequired()
                .HasConversion(ListJson<SettingField>.Converter, ListJson<SettingField>.Comparer);
            action.Property(a => a.ChoiceValues)
                .IsRequired()
                .HasConversion(ListJson<PrinterUserActionChoice>.Converter, ListJson<PrinterUserActionChoice>.Comparer);
        });

        // Stored from its field: EF converts only the list type itself, not the read-only view the printer shows.
        builder.Ignore(p => p.HiddenActionIds);
        builder.Property<List<string>>("_hiddenActionIds")
            .HasColumnName(nameof(Printer.HiddenActionIds))
            .IsRequired()
            .HasConversion(ListJson<string>.Converter, ListJson<string>.Comparer);
        builder.Ignore(p => p.PinnedActionIds);
        builder.Property<List<string>>("_pinnedActionIds")
            .HasColumnName(nameof(Printer.PinnedActionIds))
            .IsRequired()
            .HasConversion(ListJson<string>.Converter, ListJson<string>.Comparer);
        builder.Ignore(p => p.UnpinnedActionIds);
        builder.Property<List<string>>("_unpinnedActionIds")
            .HasColumnName(nameof(Printer.UnpinnedActionIds))
            .IsRequired()
            .HasConversion(ListJson<string>.Converter, ListJson<string>.Comparer);
        builder.Ignore(p => p.ActionCustomizations);
        builder.Property<List<PrinterActionCustomization>>("_actionCustomizations")
            .HasColumnName(nameof(Printer.ActionCustomizations))
            .IsRequired()
            .HasConversion(ListJson<PrinterActionCustomization>.Converter, ListJson<PrinterActionCustomization>.Comparer);
        builder.Ignore(p => p.ActionOrder);
        builder.Property<List<string>>("_actionOrder")
            .HasColumnName(nameof(Printer.ActionOrder))
            .IsRequired()
            .HasConversion(ListJson<string>.Converter, ListJson<string>.Comparer);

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
