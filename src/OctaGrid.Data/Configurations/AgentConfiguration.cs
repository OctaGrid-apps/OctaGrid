using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OctaGrid.Data.Models;

namespace OctaGrid.Data.Configurations;

internal sealed class AgentConfiguration : EntityConfiguration<Agent>
{
    protected override void ConfigureEntity(EntityTypeBuilder<Agent> builder)
    {
        builder.Property(u => u.Name)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(u => u.TokenPrefix)
            .HasMaxLength(32);

        builder.HasIndex(u => u.TokenPrefix);

        // Part of the agent, loaded with it.
        builder.OwnsOne(a => a.Status, status =>
        {
            status.ToTable("AgentStatus");
            status.WithOwner().HasForeignKey(s => s.AgentId);
            status.HasKey(s => s.AgentId);

            status.Property(s => s.State)
                .IsRequired()
                .HasConversion<string>()
                .HasMaxLength(20);
        });

        // By id only, as between aggregates.
        builder.HasOne<Workspace>()
            .WithMany()
            .HasForeignKey(s => s.WorkspaceId)
            .IsRequired();
    }
}
