using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Data.Configurations;

internal sealed class LibraryFileConfiguration : EntityConfiguration<LibraryFile>
{
    private static readonly ValueConverter<IReadOnlyList<PrintPlate>, string> PlatesConverter = new(
        plates => Serialize(plates),
        json => Deserialize(json));

    // Plates are set once, when the file is added, and never changed in place.
    private static readonly ValueComparer<IReadOnlyList<PrintPlate>> PlatesComparer = new(
        (a, b) => ReferenceEquals(a, b),
        plates => plates.Count,
        plates => plates);

    protected override void ConfigureEntity(EntityTypeBuilder<LibraryFile> builder)
    {
        builder.Property(f => f.Name)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(f => f.NormalizedName)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(f => f.Kind)
            .HasConversion<string>()
            .HasMaxLength(32);

        builder.Property(f => f.Sha256)
            .IsRequired()
            .HasMaxLength(64);

        builder.Property(f => f.MaterialType)
            .HasMaxLength(200);

        builder.Property(f => f.ThumbnailContentType)
            .HasMaxLength(64);

        builder.Property(f => f.Plates)
            .HasConversion(PlatesConverter, PlatesComparer);

        // Removing a folder that still holds a file fails, so a file added while its folder is deleted is not lost.
        builder.HasOne<LibraryFolder>()
            .WithMany()
            .HasForeignKey(f => f.FolderId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(f => new { f.FolderId, f.NormalizedName })
            .IsUnique();

        builder.HasIndex(f => f.WorkspaceId);
    }

    private static string Serialize(IReadOnlyList<PrintPlate> plates) =>
        JsonSerializer.Serialize(plates, (JsonSerializerOptions?)null);

    private static IReadOnlyList<PrintPlate> Deserialize(string json) =>
        JsonSerializer.Deserialize<List<PrintPlate>>(json, (JsonSerializerOptions?)null) ?? [];
}
