using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Tests;

public class BambuFileCacheTests
{
    private static readonly DateTimeOffset Monday = new(2026, 11, 2, 9, 30, 0, TimeSpan.Zero);

    private static BambuFileCache.Entry Entry(long size, DateTimeOffset? modifiedAt) =>
        new(size, modifiedAt, new PrintMetadata("a.gcode.3mf", size, "PLA", 0.4, 60, modifiedAt), [1, 2, 3]);

    [Fact]
    public void A_file_read_before_is_found_while_its_size_and_time_are_the_same()
    {
        var cache = new BambuFileCache();
        cache.Store("a.gcode.3mf", Entry(100, Monday));

        Assert.True(cache.TryGet("a.gcode.3mf", 100, Monday, out var entry));
        Assert.Equal([1, 2, 3], entry.Thumbnail);
    }

    [Theory]
    [InlineData(101, 0)]
    [InlineData(100, 1)]
    public void A_file_that_changed_is_read_again(long size, int minutesLater)
    {
        var cache = new BambuFileCache();
        cache.Store("a.gcode.3mf", Entry(100, Monday));

        Assert.False(cache.TryGet("a.gcode.3mf", size, Monday.AddMinutes(minutesLater), out _));
    }

    [Fact]
    public void A_listing_forgets_the_files_that_are_gone()
    {
        var cache = new BambuFileCache();
        cache.Store("a.gcode.3mf", Entry(100, Monday));
        cache.Store("b.gcode.3mf", Entry(200, Monday));

        cache.SetListing(["b.gcode.3mf"]);

        Assert.False(cache.TryGet("a.gcode.3mf", 100, Monday, out _));
        Assert.True(cache.TryGet("b.gcode.3mf", 200, Monday, out _));
    }

    [Theory]
    [InlineData("480g VD P2S.Husky down platform_PETG_23h49m", "480g VD P2S.Husky down platform_PETG_23h49m.gcode.3mf")]
    [InlineData("rubber bolt", "rubber bolt_TPU_40m26s.gcode.3mf")]
    [InlineData("KOIN-DOC", "KOIN-DOC.3mf")]
    [InlineData("koin-doc.3mf", "KOIN-DOC.3mf")]
    public void A_print_job_is_matched_to_its_file_on_the_card(string jobName, string expected)
    {
        string[] files =
        [
            "480g VD P2S.Husky down platform_PETG_23h49m.gcode.3mf",
            "rubber bolt_TPU_40m26s.gcode.3mf",
            "KOIN-DOC.3mf",
            "KOIN-DOC_PLA_7h18m.gcode.3mf",
        ];

        Assert.Equal(expected, BambuFileCache.ResolveJobFile(jobName, files));
    }

    [Theory]
    [InlineData("project_file")] // sent from Bambu Studio: not on the card
    [InlineData("Phone Holder")] // two exports of it: either could be the job's
    [InlineData("")]
    public void A_print_job_without_one_clear_file_has_none(string jobName)
    {
        string[] files = ["Phone Holder_PETG_12h19m.gcode.3mf", "Phone Holder_PETG_4h31m.gcode.3mf", "project_file.stl"];

        Assert.Null(BambuFileCache.ResolveJobFile(jobName, files));
    }
    [Theory]
    // P1 cloud print: the job's file is named in gcode_file.
    [InlineData("Cube + Cube", "Cube + Cube.3mf", "Cube + Cube.3mf")]
    // X1 cloud print: gcode_file is a path inside the printer, so the job name finds the file.
    [InlineData("Shadowbox", "/data/Metadata/plate_3.gcode", "Shadowbox.3mf")]
    // The job name says otherwise, but the printer names the file it prints.
    [InlineData("Phone Holder", "Phone Holder_PETG_4h31m.gcode.3mf", "Phone Holder_PETG_4h31m.gcode.3mf")]
    [InlineData("Phone Holder", "/sdcard/Phone Holder_PETG_4h31m.gcode.3mf", "Phone Holder_PETG_4h31m.gcode.3mf")]
    public void The_file_the_printer_names_finds_the_jobs_file(string jobName, string jobFile, string expected)
    {
        string[] files = ["Cube + Cube.3mf", "Shadowbox.3mf", "Phone Holder_PETG_12h19m.gcode.3mf", "Phone Holder_PETG_4h31m.gcode.3mf"];

        Assert.Equal(expected, BambuFileCache.ResolveJobFile(jobName, files, jobFile));
    }

    [Fact]
    public void A_job_name_with_an_escaped_character_finds_its_file()
    {
        string[] files = ["Salt &amp Pepper.3mf", "Salt & Pepper.3mf"];

        Assert.Equal("Salt & Pepper.3mf", BambuFileCache.ResolveJobFile("Salt &amp; Pepper", files));
    }

    [Fact]
    public void The_oldest_thumbnails_are_dropped_when_all_together_pass_the_limit()
    {
        // Each entry's thumbnail is three bytes.
        var cache = new BambuFileCache(maxThumbnailBytes: 6);
        cache.Store("a.gcode.3mf", Entry(1, Monday));
        cache.Store("b.gcode.3mf", Entry(1, Monday));
        cache.Store("a.gcode.3mf", Entry(2, Monday)); // replaced, so now the newest
        cache.Store("c.gcode.3mf", Entry(1, Monday));

        Assert.False(cache.TryGetWithThumbnail("b.gcode.3mf", 1, Monday, out _));
        Assert.True(cache.TryGetWithThumbnail("a.gcode.3mf", 2, Monday, out _));
        Assert.True(cache.TryGetWithThumbnail("c.gcode.3mf", 1, Monday, out _));

        // The details stay, so the file list does not ask for them again.
        Assert.True(cache.TryGet("b.gcode.3mf", 1, Monday, out var entry));
        Assert.Equal("PLA", entry.Metadata.MaterialType);
        Assert.Null(entry.Thumbnail);
    }

    [Fact]
    public void Thumbnails_of_files_that_are_gone_do_not_count_against_the_limit()
    {
        var cache = new BambuFileCache(maxThumbnailBytes: 6);
        cache.Store("a.gcode.3mf", Entry(1, Monday));
        cache.Store("b.gcode.3mf", Entry(1, Monday));
        cache.SetListing(["b.gcode.3mf"]);

        cache.Store("c.gcode.3mf", Entry(1, Monday));

        Assert.True(cache.TryGetWithThumbnail("b.gcode.3mf", 1, Monday, out _));
        Assert.True(cache.TryGetWithThumbnail("c.gcode.3mf", 1, Monday, out _));
    }

    [Fact]
    public void A_failed_read_for_a_dropped_thumbnail_keeps_the_details()
    {
        var cache = new BambuFileCache(maxThumbnailBytes: 3);
        cache.Store("a.gcode.3mf", Entry(1, Monday));
        cache.Store("b.gcode.3mf", Entry(1, Monday));

        var result = cache.StoreUnread("a.gcode.3mf", Unread(1));

        Assert.Equal("PLA", result.Metadata.MaterialType);
        Assert.True(cache.TryGet("a.gcode.3mf", 1, Monday, out var entry));
        Assert.Equal("PLA", entry.Metadata.MaterialType);

        // Still to be read again for its picture.
        Assert.False(cache.TryGetWithThumbnail("a.gcode.3mf", 1, Monday, out _));
    }

    [Fact]
    public void A_failed_read_of_a_new_or_changed_file_is_kept_until_the_file_changes()
    {
        var cache = new BambuFileCache();
        cache.Store("a.gcode.3mf", Entry(1, Monday));

        var result = cache.StoreUnread("a.gcode.3mf", Unread(2));

        Assert.Null(result.Metadata.MaterialType);
        Assert.False(cache.TryGet("a.gcode.3mf", 1, Monday, out _));
        Assert.True(cache.TryGetWithThumbnail("a.gcode.3mf", 2, Monday, out _));
    }

    private static BambuFileCache.Entry Unread(long size) =>
        new(size, Monday, new PrintMetadata("a.gcode.3mf", size, null, null, null, Monday), null);

    [Fact]
    public void A_file_without_a_picture_is_found_with_its_thumbnail_missing()
    {
        var cache = new BambuFileCache();
        cache.Store("a.gcode.3mf", Entry(1, Monday) with { Thumbnail = null });

        Assert.True(cache.TryGetWithThumbnail("a.gcode.3mf", 1, Monday, out var entry));
        Assert.Null(entry.Thumbnail);
    }

    [Fact]
    public void A_listing_forgets_only_the_files_of_the_folder_it_lists()
    {
        var cache = new BambuFileCache();
        cache.Store("a.gcode.3mf", Entry(1, Monday));
        cache.Store("cache/a.3mf", Entry(1, Monday));
        cache.Store("cache/b.3mf", Entry(1, Monday));

        cache.SetListing([]);
        Assert.False(cache.TryGet("a.gcode.3mf", 1, Monday, out _));
        Assert.True(cache.TryGet("cache/a.3mf", 1, Monday, out _));

        cache.SetListing(["b.3mf"], "cache");
        Assert.False(cache.TryGet("cache/a.3mf", 1, Monday, out _));
        Assert.True(cache.TryGet("cache/b.3mf", 1, Monday, out _));
    }
}
