using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.PrintFiles;

namespace OctaGrid.Application.Library;

/// <summary>What a staged file turned out to be.</summary>
internal sealed record InspectedFile(LibraryFileKind Kind, LibraryDetails Details, byte[]? Thumbnail, string? ThumbnailContentType);

/// <summary>Decides from the content, not only the name, what a file is. The content is untrusted.</summary>
internal static class LibraryFileInspector
{
    private const int GcodeCheckBytes = 64 * 1024;

    // The file chooses what it lists, and all of it is stored and sent with every listing.
    private const int MaxMaterialLength = 200;
    private const int MaxPlates = 100;
    private const int MaxFilamentsPerPlate = 32;
    private const int MaxFilamentTypeLength = 32;

    /// <exception cref="ValidationException">The content is not what the name says it is.</exception>
    public static async Task<InspectedFile> InspectAsync(StagedFile staged, string name, CancellationToken cancellationToken)
    {
        if (staged.SizeBytes == 0)
        {
            throw new ValidationException("file", "The file is empty.");
        }

        await using var stream = staged.OpenRead();
        if (!name.EndsWith(".3mf", StringComparison.OrdinalIgnoreCase))
        {
            await CheckTextAsync(stream, cancellationToken);
            var gcode = await GcodeReader.ReadAsync(stream, cancellationToken);
            return Inspected(LibraryFileKind.Gcode, Details(gcode.Summary), gcode.Thumbnail);
        }

        ThreeMfContent content;
        try
        {
            content = ThreeMfExtractor.Read(stream);
        }
        catch (InvalidDataException)
        {
            throw new ValidationException("file", "The file is not a readable 3MF.");
        }

        var details = Details(content.Summary) with
        {
            Plates = content.Plates
                .Take(MaxPlates)
                .Select(p => new PrintPlate(
                    p.Index,
                    EstimatedTimeSeconds: p.EstimatedTimeSeconds,
                    FilamentWeightGrams: p.WeightGrams,
                    Filaments: p.Filaments
                        .Take(MaxFilamentsPerPlate)
                        .Select(f => new PlateFilament(Cut(f.Type, MaxFilamentTypeLength), f.Color.Length > 0 ? f.Color : null))
                        .ToList()))
                .ToList(),
        };

        return Inspected(
            content.HasPlateGcode ? LibraryFileKind.SlicedThreeMf : LibraryFileKind.ProjectThreeMf,
            details,
            content.Thumbnail);
    }

    private static LibraryDetails Details(SliceSummary summary) => new(
        summary.MaterialType is { } material ? Cut(material, MaxMaterialLength) : null,
        summary.NozzleDiameter,
        summary.EstimatedTimeSeconds,
        summary.FilamentWeightGrams);

    // Only a picture the client can show is kept.
    private static InspectedFile Inspected(LibraryFileKind kind, LibraryDetails details, byte[]? picture)
    {
        var contentType = ContentTypeOf(picture);
        return new InspectedFile(kind, details, contentType is null ? null : picture, contentType);
    }

    private static string Cut(string value, int maxLength) => value[..Math.Min(value.Length, maxLength)];

    // G-code is text; a zero byte means a binary file with the wrong extension.
    private static async Task CheckTextAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[GcodeCheckBytes];
        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        if (buffer.AsSpan(0, read).Contains((byte)0))
        {
            throw new ValidationException("file", "The file is not G-code text.");
        }
    }

    private static string? ContentTypeOf(byte[]? picture) => picture switch
    {
        [0x89, 0x50, 0x4E, 0x47, ..] => "image/png",
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        _ => null,
    };
}
