using System.IO.Compression;
using System.Text;

namespace OctaGrid.PrintFiles.Tests;

/// <summary>What is read from a sliced 3MF, and what is refused.</summary>
public class ThreeMfExtractorTests
{
    // slice_info.config of a two-plate, two-material Bambu Studio project, trimmed to the fields read.
    private const string SliceInfo = """
        <?xml version="1.0" encoding="UTF-8"?>
        <config>
          <plate>
            <metadata key="index" value="1"/>
            <metadata key="prediction" value="3600"/>
            <filament id="1" type="PLA" color="#FFFFFF" used_m="4.10" used_g="12.25" nozzle_diameter="0.4"/>
            <filament id="2" type="PETG" color="#000000" used_m="1.00" used_g="3.5"/>
          </plate>
          <plate>
            <metadata key="index" value="2"/>
            <metadata key="prediction" value="600"/>
            <filament id="1" type="PLA" color="#FFFFFF" used_m="1.00" used_g="2.25"/>
          </plate>
        </config>
        """;

    private static MemoryStream ThreeMf(string? sliceInfo)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (sliceInfo is not null)
            {
                using var writer = new StreamWriter(archive.CreateEntry("Metadata/slice_info.config").Open(), Encoding.UTF8);
                writer.Write(sliceInfo);
            }
        }

        stream.Position = 0;
        return stream;
    }

    [Fact]
    public void The_filament_weight_is_summed_over_materials_and_plates()
    {
        using var file = ThreeMf(SliceInfo);

        var (metadata, _) = ThreeMfExtractor.ExtractFromStream(file, "project.gcode.3mf", 5_000_000_000);

        Assert.Equal(18.0, metadata.FilamentWeightGrams);
        Assert.Equal(4200, metadata.EstimatedTimeSeconds);
        Assert.Equal("PLA, PETG", metadata.MaterialType);
        Assert.Equal(5_000_000_000, metadata.FileSize); // over int.MaxValue
    }

    [Fact]
    public void A_file_that_records_no_filament_use_has_no_weight()
    {
        using var file = ThreeMf(SliceInfo.Replace(" used_g=\"12.25\"", "").Replace(" used_g=\"3.5\"", "").Replace(" used_g=\"2.25\"", ""));

        var (metadata, _) = ThreeMfExtractor.ExtractFromStream(file, "project.gcode.3mf");

        Assert.Null(metadata.FilamentWeightGrams);
    }

    [Fact]
    public void A_picture_over_the_limit_is_left_out()
    {
        using var file = Archive(("Metadata/plate_1.png", new byte[PrintFileLimits.MaxThumbnailBytes + 1]));

        var (_, thumbnail) = ThreeMfExtractor.ExtractFromStream(file, "project.gcode.3mf");

        Assert.Null(thumbnail);
    }

    [Fact]
    public void Slice_info_over_the_limit_is_not_read()
    {
        var oversized = Encoding.UTF8.GetBytes(SliceInfo + new string(' ', PrintFileLimits.MaxMetadataBytes));
        using var file = Archive((BambuSliceInfo.EntryName, oversized));

        var (metadata, _) = ThreeMfExtractor.ExtractFromStream(file, "project.gcode.3mf");

        Assert.Null(metadata.MaterialType);
        Assert.Null(metadata.EstimatedTimeSeconds);
    }

    [Theory]
    [InlineData(PrintFileLimits.MaxXmlDepth, "PLA")]
    [InlineData(PrintFileLimits.MaxXmlDepth + 1, null)]
    public void Slice_info_nested_deeper_than_the_limit_is_not_read(int depth, string? material)
    {
        // The root and the filament are two of the levels.
        var nesting = depth - 2;
        var sliceInfo = Encoding.UTF8.GetBytes(
            $"<config>{string.Concat(Enumerable.Repeat("<a>", nesting))}<filament type=\"PLA\"/>{string.Concat(Enumerable.Repeat("</a>", nesting))}</config>");

        Assert.Equal(material, BambuSliceInfo.ReadSummary(sliceInfo).MaterialType);
    }

    [Fact]
    public void An_archive_with_too_many_entries_is_refused()
    {
        using var file = Archive(Enumerable.Range(0, PrintFileLimits.MaxEntries + 1)
            .Select(i => ($"{i}", Array.Empty<byte>()))
            .ToArray());

        Assert.Throws<InvalidDataException>(() => ThreeMfExtractor.ExtractFromStream(file, "project.gcode.3mf"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("""{ "filament_type": "\uD800" }""")]
    public void Damaged_project_settings_leave_the_details_empty(string settings)
    {
        using var file = Archive(("Metadata/project_settings.config", Encoding.UTF8.GetBytes(settings)));

        var (metadata, _) = ThreeMfExtractor.ExtractFromStream(file, "project.3mf");

        Assert.Null(metadata.MaterialType);
        Assert.Null(metadata.NozzleDiameter);
    }

    [Theory]
    [InlineData("""["nan"]""")]
    [InlineData("""["Infinity"]""")]
    [InlineData("\"1e999\"")]
    [InlineData("1e999")]
    public void A_nozzle_in_project_settings_that_is_not_a_finite_number_is_not_recorded(string nozzle)
    {
        using var file = Archive(("Metadata/project_settings.config", Encoding.UTF8.GetBytes($$"""{ "nozzle_diameter": {{nozzle}}, "filament_type": ["PLA"] }""")));

        var (metadata, _) = ThreeMfExtractor.ExtractFromStream(file, "project.3mf");

        Assert.Null(metadata.NozzleDiameter);
        Assert.Equal("PLA", metadata.MaterialType);
    }

    [Fact]
    public void Project_settings_that_start_with_a_byte_order_mark_are_read()
    {
        byte[] settings = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("""{ "nozzle_diameter": ["0.4"], "filament_type": ["PLA"] }""")];
        using var file = Archive(("Metadata/project_settings.config", settings));

        var (metadata, _) = ThreeMfExtractor.ExtractFromStream(file, "project.3mf");

        Assert.Equal(0.4, metadata.NozzleDiameter);
        Assert.Equal("PLA", metadata.MaterialType);
    }

    [Theory]
    [InlineData("Metadata/plate_1.gcode", true)]
    [InlineData("Metadata/plate_12.gcode", true)]
    [InlineData("Metadata/plate_1.gcode.md5", false)]
    [InlineData("Metadata/plate_.gcode", false)]
    [InlineData("3D/3dmodel.model", false)]
    public void A_file_is_sliced_when_it_holds_plate_gcode(string entry, bool sliced)
    {
        using var file = Archive((entry, [1]));

        Assert.Equal(sliced, ThreeMfExtractor.Read(file).HasPlateGcode);
    }

    [Theory]
    [InlineData("Infinity")]
    [InlineData("NaN")]
    [InlineData("1e999")]
    public void A_value_that_is_not_a_finite_number_is_not_recorded(string value)
    {
        var sliceInfo = Encoding.UTF8.GetBytes($"""
            <config>
              <plate>
                <metadata key="index" value="1"/>
                <metadata key="prediction" value="{value}"/>
                <metadata key="weight" value="{value}"/>
                <filament id="1" type="PLA" used_g="{value}" nozzle_diameter="{value}"/>
              </plate>
            </config>
            """);

        var summary = BambuSliceInfo.ReadSummary(sliceInfo);
        var plate = Assert.Single(BambuSliceInfo.ReadPlates(sliceInfo));

        Assert.Null(summary.NozzleDiameter);
        Assert.Null(summary.EstimatedTimeSeconds);
        Assert.Null(summary.FilamentWeightGrams);
        Assert.Null(plate.EstimatedTimeSeconds);
        Assert.Null(plate.WeightGrams);
    }

    private static MemoryStream Archive(params (string Name, byte[] Content)[] entries)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(content);
            }
        }

        stream.Position = 0;
        return stream;
    }
}
