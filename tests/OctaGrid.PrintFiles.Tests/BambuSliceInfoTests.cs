using System.Text;

namespace OctaGrid.PrintFiles.Tests;

/// <summary>The plates and totals read from <c>Metadata/slice_info.config</c>.</summary>
public class BambuSliceInfoTests
{
    [Fact]
    public void The_sliced_plates_and_their_filaments_are_read_from_slice_info()
    {
        var sliceInfo = Encoding.UTF8.GetBytes("""
            <?xml version="1.0" encoding="UTF-8"?>
            <config>
              <plate>
                <metadata key="index" value="3"/>
                <filament id="1" type="PLA" color="#ffffff" used_g="12.25"/>
                <filament id="4" type="PETG" color="#000000" used_g="3.5"/>
              </plate>
            </config>
            """);

        var plate = Assert.Single(BambuSliceInfo.ReadPlates(sliceInfo));

        Assert.Equal(3, plate.Index);
        Assert.Equal([new BambuPlateFilament(1, "PLA", "FFFFFF"), new BambuPlateFilament(4, "PETG", "000000")], plate.Filaments);
    }

    [Fact]
    public void A_plates_time_and_weight_come_from_slice_info()
    {
        var sliceInfo = Encoding.UTF8.GetBytes("""
            <config>
              <plate>
                <metadata key="index" value="2"/>
                <metadata key="prediction" value="2460"/>
                <metadata key="weight" value="15.30"/>
                <filament id="1" type="PLA" color="#FFFFFF"/>
              </plate>
            </config>
            """);

        var plate = Assert.Single(BambuSliceInfo.ReadPlates(sliceInfo));

        Assert.Equal(2460, plate.EstimatedTimeSeconds);
        Assert.Equal(15.3, plate.WeightGrams);
    }

    [Theory]
    [InlineData("Metadata/plate_2.png", "image/png")]
    [InlineData("Metadata/plate_2.jpg", "image/jpeg")]
    [InlineData("Metadata/PLATE_2.JPEG", "image/jpeg")]
    public void A_plates_picture_is_found_in_any_format_with_its_content_type(string entry, string contentType)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            [entry] = [1, 2, 3],
            ["Metadata/plate_1.png"] = [9],
        };

        var picture = BambuSliceInfo.PlatePicture(new BambuPlate(2, []), entries);

        Assert.Equal(contentType, picture?.ContentType);
        Assert.Equal([1, 2, 3], picture?.Data);
    }

    [Fact]
    public void A_png_plate_picture_is_preferred_over_a_jpeg()
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Metadata/plate_1.jpg"] = [1],
            ["Metadata/plate_1.png"] = [2],
        };

        Assert.Equal("image/png", BambuSliceInfo.PlatePicture(new BambuPlate(1, []), entries)?.ContentType);
    }

    [Fact]
    public void A_plate_without_a_picture_has_none() =>
        Assert.Null(BambuSliceInfo.PlatePicture(new BambuPlate(3, []), new Dictionary<string, byte[]>()));

    [Fact]
    public void Slice_info_that_is_not_XML_has_no_plates() =>
        Assert.Empty(BambuSliceInfo.ReadPlates(Encoding.UTF8.GetBytes("not xml")));

    [Theory]
    [InlineData("Metadata/plate_1.png", true)]
    [InlineData("Metadata/plate_12.png", true)]
    [InlineData("metadata/PLATE_3.PNG", true)]
    [InlineData("Metadata/plate_4.jpg", true)]
    [InlineData("Metadata/plate_5.jpeg", true)]
    [InlineData("Metadata/plate_1_small.jpg", false)]
    [InlineData("Metadata/plate_1.webp", false)]
    [InlineData("Metadata/plate_1_small.png", false)]
    [InlineData("Metadata/plate_no_light_1.png", false)]
    [InlineData("Metadata/plate_.png", false)]
    [InlineData("Metadata/plate_1.gcode", false)]
    [InlineData("Metadata/top_1.png", false)]
    public void The_start_plan_reads_only_the_plate_pictures(string entry, bool isPicture) =>
        Assert.Equal(isPicture, BambuSliceInfo.IsPlatePicture(entry));

    [Fact]
    public void Slice_info_with_a_DTD_is_not_read()
    {
        var sliceInfo = Encoding.UTF8.GetBytes("""
            <!DOCTYPE config [<!ENTITY type "PLA">]>
            <config><plate><metadata key="index" value="1"/><filament id="1" type="&type;"/></plate></config>
            """);

        Assert.Empty(BambuSliceInfo.ReadPlates(sliceInfo));
        Assert.Equal(new SliceSummary(), BambuSliceInfo.ReadSummary(sliceInfo));
    }
}
