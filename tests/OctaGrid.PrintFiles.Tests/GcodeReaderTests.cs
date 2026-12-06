using System.Text;

namespace OctaGrid.PrintFiles.Tests;

public class GcodeReaderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static byte[] OrcaSample => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Samples", "orcaslicer-2.5.2.gcode"));

    private static Task<GcodeContent> Read(byte[] content) => GcodeReader.ReadAsync(new MemoryStream(content), Token);

    private static Task<GcodeContent> Read(string content) => Read(Encoding.UTF8.GetBytes(content));

    [Fact]
    public async Task What_OrcaSlicer_records_is_read()
    {
        var content = await Read(OrcaSample);

        Assert.Equal("PLA", content.Summary.MaterialType);
        Assert.Equal(0.4, content.Summary.NozzleDiameter);
        Assert.Equal(10110, content.Summary.EstimatedTimeSeconds);
        Assert.Equal(60.33, content.Summary.FilamentWeightGrams);
        Assert.Equal<byte>([0x89, 0x50, 0x4E, 0x47], content.Thumbnail!.Take(4));
    }

    [Fact]
    public async Task The_totals_are_found_after_a_long_print()
    {
        var sample = Encoding.UTF8.GetString(OrcaSample);
        var end = sample.IndexOf("; EXECUTABLE_BLOCK_END", StringComparison.Ordinal);
        var moves = string.Concat(Enumerable.Repeat("G1 X10 Y10 E0.1\n", 400_000));

        var content = await Read(sample[..end] + moves + sample[end..]);

        Assert.Equal(10110, content.Summary.EstimatedTimeSeconds);
        Assert.NotNull(content.Thumbnail);
    }

    [Fact]
    public async Task A_file_without_slicer_comments_has_no_details()
    {
        var content = await Read("G28\nG1 X10\n");

        Assert.Equal(new SliceSummary(), content.Summary);
        Assert.Null(content.Thumbnail);
    }

    [Theory]
    [InlineData("; estimated printing time (normal mode) = 999999999999d")]
    [InlineData("; estimated printing time (normal mode) = soon")]
    [InlineData("; total filament used [g] = Infinity")]
    [InlineData("; total filament used [g] = -3")]
    [InlineData("; nozzle_diameter = NaN")]
    [InlineData("; filament_type = ")]
    [InlineData("; thumbnail begin 32x32 4\n; ****\n; thumbnail end")]
    [InlineData("; thumbnail begin 999999999999x2 4\n; iVBO\n; thumbnail end")]
    [InlineData("; thumbnail begin 32x32 4\n; iVBO")]
    [InlineData("; = = = =")]
    [InlineData("; = ")]
    [InlineData("; estimated printing time (normal mode) = ١h")]
    [InlineData("; thumbnail begin ٣x2 4\n; iVBO\n; thumbnail end")]
    public async Task Values_that_make_no_sense_are_left_out(string comments)
    {
        var content = await Read(comments + "\n");

        Assert.Equal(new SliceSummary(), content.Summary);
        Assert.Null(content.Thumbnail);
    }
}
