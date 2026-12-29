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

    // From a file sliced for an H2D, which printed filament 1 with the right nozzle and filament 2 with the left one.
    private const string TwoNozzlePlate = """
        <config>
          <plate>
            <metadata key="index" value="1"/>
            <metadata key="printer_model_id" value="O1D"/>
            <metadata key="enable_filament_dynamic_map" value="false"/>
            <metadata key="filament_maps" value="2 1"/>
            <filament id="1" tray_info_idx="GFA00" type="PLA" color="#000000" used_m="42.48" used_g="128.74" group_id="1"/>
            <filament id="2" tray_info_idx="GFA00" type="PLA" color="#FFFFFF" used_m="42.05" used_g="127.44" group_id="0"/>
          </plate>
        </config>
        """;

    [Fact]
    public void A_plate_names_the_printer_model_it_was_sliced_for()
    {
        Assert.Equal("O1D", Assert.Single(BambuSliceInfo.ReadPlates(Encoding.UTF8.GetBytes(TwoNozzlePlate))).PrinterModelId);

        var withoutModel = TwoNozzlePlate.Replace("printer_model_id", "other", StringComparison.Ordinal);
        Assert.Null(Assert.Single(BambuSliceInfo.ReadPlates(Encoding.UTF8.GetBytes(withoutModel))).PrinterModelId);
    }

    private static IEnumerable<int?> Nozzles(string sliceInfo, string? projectSettings) =>
        Assert.Single(BambuSliceInfo.ReadPlates(Encoding.UTF8.GetBytes(sliceInfo), projectSettings is null ? null : Encoding.UTF8.GetBytes(projectSettings)))
            .Filaments.Select(f => f.Nozzle);

    [Fact]
    public void Each_filament_has_the_nozzle_its_plate_was_sliced_with()
    {
        Assert.Equal([0, 1], Nozzles(TwoNozzlePlate, """{ "filament_map": ["1", "1"], "physical_extruder_map": ["1", "0"] }"""));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{ "physical_extruder_map": ["0"] }""")]
    [InlineData("""{ "physical_extruder_map": ["1", "x"] }""")]
    [InlineData("""{ "physical_extruder_map": [1, 0] }""")]
    public void Without_settings_for_two_nozzles_a_filament_has_no_nozzle(string? projectSettings)
    {
        Assert.Equal([null, null], Nozzles(TwoNozzlePlate, projectSettings));
    }

    [Fact]
    public void A_filament_that_may_change_nozzles_has_none()
    {
        var sliceInfo = TwoNozzlePlate.Replace("value=\"false\"", "value=\"true\"", StringComparison.Ordinal);

        Assert.Equal([null, null], Nozzles(sliceInfo, """{ "physical_extruder_map": ["1", "0"] }"""));
    }

    [Theory]
    [InlineData("2")]
    [InlineData("2 3")]
    [InlineData("2 x")]
    public void A_filament_without_a_valid_extruder_has_no_nozzle(string filamentMaps)
    {
        var sliceInfo = TwoNozzlePlate.Replace("2 1", filamentMaps, StringComparison.Ordinal);

        Assert.Equal([0, null], Nozzles(sliceInfo, """{ "physical_extruder_map": ["1", "0"] }"""));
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
