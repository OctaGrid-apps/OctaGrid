using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OctaGrid.Data.Models;

namespace OctaGrid.Data.Configurations;

internal sealed class LibraryConfiguration : EntityConfiguration<Library>
{
    protected override void ConfigureEntity(EntityTypeBuilder<Library> builder)
    {
        builder.HasOne<Workspace>()
            .WithMany()
            .HasForeignKey(l => l.WorkspaceId)
            .IsRequired();

        // One per workspace, also when two are created at the same time.
        builder.HasIndex(l => l.WorkspaceId)
            .IsUnique();

        builder.Ignore(l => l.Root);
    }
}
