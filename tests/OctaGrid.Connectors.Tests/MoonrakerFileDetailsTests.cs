using System.Text.Json;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// Moonraker files list at once from one listing, and what the slicer recorded is read only for the files the app shows.
/// </summary>
public class MoonrakerFileDetailsTests
{
    // A server.files.list answer, trimmed to the fields read.
    private const string Listing = """
        [
          { "path": "benchy.gcode", "modified": 1764000000.5, "size": 2048, "permissions": "rw" },
          { "path": "parts/bracket.gcode", "modified": 1763000000, "size": 4096 },
          { "path": "", "size": 1 },
          { "size": 1 }
        ]
        """;

    [Fact]
    public void The_listing_gives_each_files_path_size_and_date_with_the_details_still_to_read()
    {
        var files = MoonrakerClient.ParseListing(JsonDocument.Parse(Listing).RootElement);

        Assert.Equal(["benchy.gcode", "parts/bracket.gcode"], files.Select(f => f.FileName));
        Assert.All(files, f => Assert.True(f.DetailsPending));
        Assert.Equal(2048, files[0].FileSize);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_764_000_000_500), files[0].ModifiedAt);
        Assert.Null(files[0].MaterialType);
    }

    [Fact]
    public void A_listing_that_is_not_a_list_has_no_files() =>
        Assert.Empty(MoonrakerClient.ParseListing(JsonDocument.Parse("""{ "error": "nope" }""").RootElement));

    [Fact]
    public void The_details_come_from_the_metadata_and_the_size_and_date_from_the_listing()
    {
        var listed = new PrintMetadata("benchy.gcode", 2048, null, null, null, DateTimeOffset.UnixEpoch, DetailsPending: true);
        var read = new MoonrakerFileClient.FileMetadataResult("benchy.gcode", 9999, "PLA", 0.4, 3600, null, default, 12.5, 4100);

        var file = MoonrakerClient.Describe(listed, read);

        Assert.Equal(new PrintMetadata("benchy.gcode", 2048, "PLA", 0.4, 3600, DateTimeOffset.UnixEpoch, 12.5) { FilamentLengthMm = 4100 }, file);
    }

    [Fact]
    public void A_file_whose_metadata_cannot_be_read_keeps_what_the_listing_said_and_is_not_asked_for_again()
    {
        var listed = new PrintMetadata("benchy.gcode", 2048, null, null, null, DateTimeOffset.UnixEpoch, DetailsPending: true);

        var file = MoonrakerClient.Describe(listed, default);

        Assert.Equal(listed with { DetailsPending = false }, file);
    }
}
