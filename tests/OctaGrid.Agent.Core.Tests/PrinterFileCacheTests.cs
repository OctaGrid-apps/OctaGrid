using System.Text.Json;
using OctaGrid.Agent.Core.Files;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Agent.Core.Tests;

/// <summary>
/// The agent's file cache: what it keeps across restarts, when an entry no longer matches its file, and
/// cleanup after swapped cards, removed printers and printers that never return.
/// </summary>
public sealed class PrinterFileCacheTests : IDisposable
{
    private static readonly DateTimeOffset Monday = new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "octagrid-file-cache-tests", Guid.NewGuid().ToString("N"));
    private readonly ManualTime _time = new(Monday);
    private readonly Guid _printer = Guid.NewGuid();

    private sealed class ManualTime : TimeProvider
    {
        public ManualTime(DateTimeOffset now)
        {
            Now = now;
        }

        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    // A new instance reads what an earlier one saved, as after an agent restart.
    private PrinterFileCache Cache(
        long maxBytes = PrinterFileCache.DefaultMaxBytes,
        long maxPrinterBytes = PrinterFileCache.DefaultMaxPrinterBytes,
        int maxPrinterEntries = PrinterFileCache.DefaultMaxPrinterEntries) =>
        new(_root, _time, maxBytes: maxBytes, maxPrinterBytes: maxPrinterBytes, maxPrinterEntries: maxPrinterEntries);

    private static PrintMetadata Listed(string name, long size = 1000) => new(name, size, null, null, null, Monday, DetailsPending: true);

    private static PrintMetadata Read(string name, long size = 1000) => new(name, size, "PLA", 0.4, 600, Monday, 12.5);

    private static PrintThumbnail Thumbnail(byte[] data) => new("image/png", data);

    private async Task ReadOnceAsync(PrinterFileCache cache, string name, long size = 1000, byte[]? thumbnail = null)
    {
        await cache.ApplyListingAsync(_printer, [Listed(name, size)], Ct);
        await cache.StoreDetailsAsync(_printer, [Read(name, size)], Ct);
        if (thumbnail is not null)
        {
            await cache.StoreThumbnailAsync(_printer, name, Thumbnail(thumbnail), Ct);
        }
    }

    [Fact]
    public async Task Details_and_thumbnails_read_before_a_restart_are_not_read_again()
    {
        await ReadOnceAsync(Cache(), "a.3mf", thumbnail: Png);

        var afterRestart = Cache();
        var listing = await afterRestart.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct);

        var file = Assert.Single(listing);
        Assert.False(file.DetailsPending);
        Assert.Equal("PLA", file.MaterialType);
        Assert.Equal(Png, (await afterRestart.GetThumbnailAsync(_printer, "a.3mf", Ct))?.Data);
    }

    [Fact]
    public async Task Nothing_kept_of_a_replaced_file_comes_back_with_a_listing_that_looks_the_same()
    {
        var cache = Cache();
        await ReadOnceAsync(cache, "a.3mf", thumbnail: Png);

        await cache.ForgetAsync(_printer, "A.3mf");
        Assert.Null(await cache.GetThumbnailAsync(_printer, "a.3mf", Ct));
        var listing = await cache.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct);

        Assert.True(Assert.Single(listing).DetailsPending);
        Assert.Null(await cache.GetThumbnailAsync(_printer, "a.3mf", Ct));
    }

    [Fact]
    public async Task A_file_replaced_right_after_a_restart_is_forgotten_and_others_are_kept()
    {
        var before = Cache();
        await before.ApplyListingAsync(_printer, [Listed("a.3mf"), Listed("b.3mf")], Ct);
        await before.StoreDetailsAsync(_printer, [Read("a.3mf"), Read("b.3mf")], Ct);

        await Cache().ForgetAsync(_printer, "a.3mf");
        var listing = await Cache().ApplyListingAsync(_printer, [Listed("a.3mf"), Listed("b.3mf")], Ct);

        Assert.Equal([true, false], listing.Select(f => f.DetailsPending));
    }

    [Fact]
    public async Task A_file_whose_thumbnail_was_not_read_is_asked_for_again()
    {
        // Connectors return null both for a file without a thumbnail and for a failed read.
        await ReadOnceAsync(Cache(), "a.3mf", thumbnail: null);

        var cache = Cache();
        await cache.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct);

        Assert.Null(await cache.GetThumbnailAsync(_printer, "a.3mf", Ct));
    }

    [Fact]
    public async Task A_file_saved_without_any_details_is_asked_for_again()
    {
        // Connectors describe a file whose read failed with what the listing said.
        var before = Cache();
        await before.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct);
        await before.StoreDetailsAsync(_printer, [Listed("a.3mf") with { DetailsPending = false }], Ct);

        var cache = Cache();
        Assert.True(Assert.Single(await cache.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct)).DetailsPending);

        await cache.StoreDetailsAsync(_printer, [Read("a.3mf")], Ct);
        Assert.Equal("PLA", Assert.Single(await cache.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct)).MaterialType);
    }

    [Fact]
    public async Task Files_whose_names_differ_only_in_case_are_kept_apart()
    {
        var cache = Cache();
        await cache.ApplyListingAsync(_printer, [Listed("Benchy.gcode"), Listed("benchy.gcode")], Ct);
        await cache.StoreThumbnailAsync(_printer, "Benchy.gcode", Thumbnail(Png), Ct);

        var afterRestart = Cache();
        var listing = await afterRestart.ApplyListingAsync(_printer, [Listed("Benchy.gcode"), Listed("benchy.gcode")], Ct);

        Assert.Equal(2, listing.Count);
        Assert.NotNull(await afterRestart.GetThumbnailAsync(_printer, "Benchy.gcode", Ct));
        Assert.Null(await afterRestart.GetThumbnailAsync(_printer, "benchy.gcode", Ct));
    }

    [Fact]
    public async Task A_file_overwritten_with_another_size_is_read_again()
    {
        await ReadOnceAsync(Cache(), "a.3mf", size: 1000, thumbnail: Png);

        var cache = Cache();
        var listing = await cache.ApplyListingAsync(_printer, [Listed("a.3mf", size: 2000)], Ct);

        Assert.True(Assert.Single(listing).DetailsPending);
        Assert.Null(await cache.GetThumbnailAsync(_printer, "a.3mf", Ct));
    }

    [Fact]
    public async Task Putting_back_a_card_that_was_swapped_out_needs_no_reading()
    {
        var cache = Cache();
        await ReadOnceAsync(cache, "on-card-a.3mf", thumbnail: Png);

        await cache.ApplyListingAsync(_printer, [Listed("on-card-b.3mf")], Ct); // card B in
        var cardABack = await cache.ApplyListingAsync(_printer, [Listed("on-card-a.3mf")], Ct);

        Assert.False(Assert.Single(cardABack).DetailsPending);
        Assert.NotNull(await cache.GetThumbnailAsync(_printer, "on-card-a.3mf", Ct));
    }

    [Fact]
    public async Task Only_files_of_the_current_listing_answer_from_the_cache()
    {
        var cache = Cache();
        await ReadOnceAsync(cache, "a.3mf", thumbnail: Png);

        await cache.ApplyListingAsync(_printer, [Listed("b.3mf")], Ct);

        // a.3mf stays cached for when its card returns, but is not on the printer now.
        Assert.Null(await cache.GetThumbnailAsync(_printer, "a.3mf", Ct));
    }

    [Fact]
    public async Task A_print_jobs_name_that_is_not_a_listed_file_is_not_kept()
    {
        var cache = Cache();
        await cache.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct);

        await cache.StoreThumbnailAsync(_printer, "rubber bolt", Thumbnail(Png), Ct);

        Assert.Null(await cache.GetThumbnailAsync(_printer, "rubber bolt", Ct));
    }

    [Fact]
    public async Task Files_no_listing_has_shown_for_thirty_days_are_forgotten()
    {
        var cache = Cache();
        await ReadOnceAsync(cache, "gone.3mf", thumbnail: Png);
        _time.Now = Monday.AddDays(20);
        await cache.ApplyListingAsync(_printer, [Listed("kept.3mf")], Ct);
        await cache.StoreDetailsAsync(_printer, [Read("kept.3mf")], Ct);

        _time.Now = Monday.AddDays(31);
        await cache.PruneAsync([_printer], Ct);

        var listing = await Cache().ApplyListingAsync(_printer, [Listed("gone.3mf"), Listed("kept.3mf")], Ct);
        Assert.True(listing.Single(f => f.FileName == "gone.3mf").DetailsPending);
        Assert.False(listing.Single(f => f.FileName == "kept.3mf").DetailsPending);
    }

    [Fact]
    public async Task A_printer_that_never_connects_again_loses_its_cache_and_folder()
    {
        await ReadOnceAsync(Cache(), "a.3mf", thumbnail: Png);
        Assert.True(Directory.Exists(PrinterFolder()));

        // Still configured, but not listed for longer than the age limit.
        _time.Now = Monday.AddDays(31);
        await Cache().PruneAsync([_printer], Ct);

        Assert.False(Directory.Exists(PrinterFolder()));
    }

    [Fact]
    public async Task A_printer_that_is_no_longer_the_agents_loses_its_cache_at_once()
    {
        var other = Guid.NewGuid();
        var cache = Cache();
        await ReadOnceAsync(cache, "a.3mf", thumbnail: Png);
        await cache.ApplyListingAsync(other, [Listed("b.3mf")], Ct);
        await cache.StoreDetailsAsync(other, [Read("b.3mf")], Ct);

        await Cache().PruneAsync([other], Ct);

        Assert.False(Directory.Exists(PrinterFolder()));
        Assert.True(Directory.Exists(Path.Combine(_root, other.ToString("N"))));
    }

    [Fact]
    public async Task Past_the_size_limit_the_files_seen_longest_ago_go_first()
    {
        var cache = Cache(maxBytes: 3000);
        var picture = new byte[1000];
        await ReadOnceAsync(cache, "old.3mf", thumbnail: picture);
        _time.Now = Monday.AddDays(1);
        await cache.ApplyListingAsync(_printer, [Listed("old.3mf"), Listed("new.3mf")], Ct);
        _time.Now = Monday.AddDays(2);
        await cache.ApplyListingAsync(_printer, [Listed("new.3mf")], Ct);
        await cache.StoreDetailsAsync(_printer, [Read("new.3mf")], Ct);

        await cache.StoreThumbnailAsync(_printer, "new.3mf", Thumbnail(picture), Ct); // past the limit

        await cache.ApplyListingAsync(_printer, [Listed("old.3mf"), Listed("new.3mf")], Ct);
        Assert.Null(await cache.GetThumbnailAsync(_printer, "old.3mf", Ct));
        Assert.NotNull(await cache.GetThumbnailAsync(_printer, "new.3mf", Ct));
    }

    [Fact]
    public async Task A_damaged_cache_is_started_again_instead_of_failing()
    {
        await ReadOnceAsync(Cache(), "a.3mf", thumbnail: Png);
        await File.WriteAllTextAsync(Path.Combine(PrinterFolder(), "index.json"), "{ not json", Ct);

        var listing = await Cache().ApplyListingAsync(_printer, [Listed("a.3mf")], Ct);

        Assert.True(Assert.Single(listing).DetailsPending);
    }

    [Fact]
    public async Task A_cache_folder_that_cannot_be_written_does_not_stop_the_listing()
    {
        // A file in place of the cache folder makes every write fail.
        Directory.CreateDirectory(Path.GetDirectoryName(_root)!);
        await File.WriteAllTextAsync(_root, "in the way", Ct);
        try
        {
            var cache = Cache();
            var listing = await cache.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct);
            await cache.StoreDetailsAsync(_printer, [Read("a.3mf")], Ct);
            await cache.StoreThumbnailAsync(_printer, "a.3mf", Thumbnail(Png), Ct);

            Assert.Single(listing);
        }
        finally
        {
            File.Delete(_root);
        }
    }

    [Fact]
    public async Task A_listing_with_more_files_than_the_entry_limit_is_returned_whole_but_only_the_limit_is_kept()
    {
        var names = Names("file", 25);

        var listing = await Cache(maxPrinterEntries: 10).ApplyListingAsync(_printer, [.. names.Select(n => Read(n))], Ct);

        Assert.Equal(names, listing.Select(f => f.FileName));
        Assert.Equal(10, (await CachedAsync(names)).Count);
    }

    [Fact]
    public async Task Listings_of_ever_new_names_stay_within_the_entry_limit_and_keep_the_newest()
    {
        var cache = Cache(maxPrinterEntries: 10);
        var all = new List<string>();
        var newest = new List<string>();
        for (var round = 0; round < 5; round++)
        {
            _time.Now = Monday.AddHours(round);
            newest = Names($"round{round}", 8);
            all.AddRange(newest);
            await cache.ApplyListingAsync(_printer, [.. newest.Select(n => Read(n))], Ct);
        }

        var cached = await CachedAsync(all);

        Assert.InRange(cached.Count, newest.Count, 10);
        Assert.All(newest, name => Assert.Contains(name, cached));
    }

    [Fact]
    public async Task Details_stored_past_the_entry_limit_replace_files_no_longer_listed()
    {
        var cache = Cache(maxPrinterEntries: 10);
        await cache.ApplyListingAsync(_printer, [.. Names("gone", 10).Select(n => Read(n))], Ct);
        var names = Names("file", 5);
        _time.Now = Monday.AddHours(1);
        await cache.ApplyListingAsync(_printer, [.. names.Select(n => Listed(n))], Ct);

        await cache.StoreDetailsAsync(_printer, [.. names.Select(n => Read(n))], Ct);

        var cached = await CachedAsync([.. Names("gone", 10), .. names]);
        Assert.Equal(10, cached.Count);
        Assert.All(names, name => Assert.Contains(name, cached));
    }

    [Fact]
    public async Task Reading_more_listed_files_than_the_entry_limit_settles_on_the_same_files()
    {
        var cache = Cache(maxPrinterEntries: 10);
        var names = Names("file", 25);
        await RefreshAsync(cache, names);
        var kept = await CachedAsync(names);
        var written = MarkIndexAsOld();

        _time.Now = Monday.AddHours(1);
        await RefreshAsync(cache, names);

        Assert.Equal(10, kept.Count);
        Assert.Equal(written, File.GetLastWriteTimeUtc(IndexPath()));
    }

    [Fact]
    public async Task A_thumbnail_past_the_printers_size_limit_replaces_only_files_no_longer_listed()
    {
        var cache = Cache(maxPrinterBytes: 50_000);
        await ReadOnceAsync(cache, "gone.3mf", thumbnail: new byte[10_000]);
        var names = Names("file", 6);
        _time.Now = Monday.AddHours(1);
        await RefreshAsync(cache, names);

        foreach (var name in names)
        {
            _time.Now = _time.Now.AddMinutes(1);
            await cache.StoreThumbnailAsync(_printer, name, Thumbnail(new byte[10_000]), Ct);
        }

        Assert.Equal(40_000, ThumbnailBytesOnDisk(PrinterFolder()));
        Assert.Equal(names, await CachedAsync(["gone.3mf", .. names]));
    }

    [Fact]
    public async Task A_file_too_large_to_keep_does_not_push_out_the_others()
    {
        var cache = Cache();
        var names = Names("file", 5);
        await cache.ApplyListingAsync(_printer, [.. names.Select(n => Read(n))], Ct);
        _time.Now = Monday.AddHours(1);
        await cache.ApplyListingAsync(_printer, [Listed("huge.3mf")], Ct);

        var material = new string('-', (int)PrinterFileCache.MaxPrinterIndexBytes);
        await cache.StoreDetailsAsync(_printer, [Read("huge.3mf") with { MaterialType = material }], Ct);

        Assert.Equal(names, await CachedAsync(["huge.3mf", .. names]));
    }

    [Fact]
    public async Task Reading_a_file_without_details_again_does_not_rewrite_the_index()
    {
        var cache = Cache();
        await cache.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct);
        await cache.StoreThumbnailAsync(_printer, "a.3mf", Thumbnail(Png), Ct);
        var written = MarkIndexAsOld();

        await cache.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct);
        await cache.StoreDetailsAsync(_printer, [Listed("a.3mf") with { DetailsPending = false }], Ct);

        Assert.Equal(written, File.GetLastWriteTimeUtc(IndexPath()));
        Assert.NotNull(await cache.GetThumbnailAsync(_printer, "a.3mf", Ct));
    }

    [Fact]
    public async Task An_index_that_cannot_be_saved_is_not_tried_again_for_another_printer()
    {
        var cache = Cache();
        Directory.CreateDirectory(IndexPath()); // In the way of the index, so its save fails.
        await cache.ApplyListingAsync(_printer, [Read("a.3mf")], Ct);
        var temp = IndexPath() + ".tmp";
        File.Delete(temp);

        await cache.ApplyListingAsync(Guid.NewGuid(), [Read("b.3mf")], Ct);

        Assert.False(File.Exists(temp));
    }

    [Fact]
    public async Task A_printer_past_the_total_size_limit_makes_room_only_from_its_own_files()
    {
        var other = Guid.NewGuid();
        var cache = Cache(maxBytes: 100_000);
        var names = Names("file", 7);
        await cache.ApplyListingAsync(other, [.. names.Select(n => Listed(n))], Ct);
        foreach (var name in names)
        {
            await cache.StoreThumbnailAsync(other, name, Thumbnail(new byte[10_000]), Ct);
        }

        _time.Now = Monday.AddHours(1);
        await cache.ApplyListingAsync(_printer, [.. names.Select(n => Listed(n))], Ct);
        foreach (var name in names)
        {
            await cache.StoreThumbnailAsync(_printer, name, Thumbnail(new byte[10_000]), Ct);
        }

        Assert.Equal(70_000, ThumbnailBytesOnDisk(Path.Combine(_root, other.ToString("N"))));
        Assert.Equal(20_000, ThumbnailBytesOnDisk(PrinterFolder()));
    }

    [Fact]
    public async Task A_printer_flooding_the_total_size_limit_does_not_evict_another_printers_files()
    {
        var other = Guid.NewGuid();
        var cache = Cache(maxBytes: 100_000);
        await cache.ApplyListingAsync(other, [Read("other.3mf")], Ct);
        await cache.StoreThumbnailAsync(other, "other.3mf", Thumbnail(new byte[10_000]), Ct);
        var names = Names("flood", 30);
        _time.Now = Monday.AddHours(1);
        await cache.ApplyListingAsync(_printer, [.. names.Select(n => Listed(n))], Ct);

        for (var i = 0; i < names.Count; i++)
        {
            _time.Now = Monday.AddHours(1).AddMinutes(i);
            await cache.StoreDetailsAsync(_printer, [Read(names[i])], Ct);
            await cache.StoreThumbnailAsync(_printer, names[i], Thumbnail(new byte[10_000]), Ct);
        }

        var afterRestart = Cache(maxBytes: 100_000);
        var listing = await afterRestart.ApplyListingAsync(other, [Listed("other.3mf")], Ct);
        Assert.False(Assert.Single(listing).DetailsPending);
        Assert.NotNull(await afterRestart.GetThumbnailAsync(other, "other.3mf", Ct));
        Assert.InRange(ThumbnailBytesOnDisk(_root), 10_000, 100_000);
    }

    [Fact]
    public async Task The_total_size_limit_counts_printers_not_used_since_the_restart()
    {
        var other = Guid.NewGuid();
        var names = Names("file", 4);
        var before = Cache(maxBytes: 50_000);
        await before.ApplyListingAsync(other, [.. names.Select(n => Listed(n))], Ct);
        foreach (var name in names.Take(3))
        {
            await before.StoreThumbnailAsync(other, name, Thumbnail(new byte[10_000]), Ct);
        }

        _time.Now = Monday.AddHours(1);
        var cache = Cache(maxBytes: 50_000);
        await cache.ApplyListingAsync(_printer, [.. names.Select(n => Listed(n))], Ct);
        foreach (var name in names)
        {
            await cache.StoreThumbnailAsync(_printer, name, Thumbnail(new byte[10_000]), Ct);
        }

        Assert.InRange(ThumbnailBytesOnDisk(_root), 10_000, 50_000);
    }

    [Fact]
    public async Task Very_long_file_names_do_not_grow_the_index_past_its_limit()
    {
        var longName = new string('\u0457', 100_000);
        var names = Enumerable.Range(0, 40).Select(i => $"{i:D2}{longName}").ToList();

        var listing = await Cache().ApplyListingAsync(_printer, [.. names.Select(n => Read(n))], Ct);

        Assert.Equal(names, listing.Select(f => f.FileName));
        var index = new FileInfo(IndexPath());
        var length = index.Exists ? index.Length : 0;
        Assert.InRange(length, 0, PrinterFileCache.MaxPrinterIndexBytes);
    }

    [Fact]
    public async Task A_listing_of_only_pending_files_writes_nothing()
    {
        await Cache().ApplyListingAsync(_printer, [Listed("a.3mf"), Listed("b.3mf")], Ct);

        Assert.False(Directory.Exists(PrinterFolder()));
    }

    [Fact]
    public async Task An_unchanged_listing_of_cached_files_does_not_rewrite_the_index()
    {
        var cache = Cache();
        await cache.ApplyListingAsync(_printer, [Read("a.3mf"), Read("b.3mf")], Ct);
        var written = MarkIndexAsOld();
        _time.Now = Monday.AddHours(1);

        await cache.ApplyListingAsync(_printer, [Listed("a.3mf"), Listed("b.3mf")], Ct);

        Assert.Equal(written, File.GetLastWriteTimeUtc(IndexPath()));
    }

    [Fact]
    public async Task A_repeated_listing_past_the_entry_limit_does_not_rewrite_the_index()
    {
        var cache = Cache(maxPrinterEntries: 10);
        var listing = Names("file", 25).Select(n => Read(n)).ToList();
        await cache.ApplyListingAsync(_printer, listing, Ct);
        var written = MarkIndexAsOld();
        _time.Now = Monday.AddHours(1);

        await cache.ApplyListingAsync(_printer, listing, Ct);

        Assert.Equal(written, File.GetLastWriteTimeUtc(IndexPath()));
    }

    [Fact]
    public async Task A_file_seen_again_before_its_last_seen_time_is_saved_does_not_expire_early()
    {
        var cache = Cache();
        await ReadOnceAsync(cache, "a.3mf");
        _time.Now = Monday.AddHours(11);
        await cache.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct);

        _time.Now = Monday.AddDays(30).AddHours(10);
        await Cache().PruneAsync([_printer], Ct);

        Assert.Equal(["a.3mf"], await CachedAsync(["a.3mf"]));
    }

    [Fact]
    public async Task A_file_seen_again_shortly_after_another_save_keeps_its_new_last_seen_time()
    {
        var cache = Cache();
        await ReadOnceAsync(cache, "a.3mf");
        _time.Now = Monday.AddDays(20);
        await cache.ApplyListingAsync(_printer, [Read("b.3mf")], Ct);
        _time.Now = Monday.AddDays(20).AddHours(1);
        await cache.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct);

        _time.Now = Monday.AddDays(45);
        await Cache().PruneAsync([_printer], Ct);

        Assert.Equal(["a.3mf"], await CachedAsync(["a.3mf"]));
    }

    [Fact]
    public async Task An_index_larger_than_its_limit_is_started_again()
    {
        await ReadOnceAsync(Cache(), "a.3mf");
        await File.AppendAllTextAsync(IndexPath(), new string(' ', (int)PrinterFileCache.MaxPrinterIndexBytes), Ct);

        var listing = await Cache().ApplyListingAsync(_printer, [Listed("a.3mf")], Ct);

        Assert.True(Assert.Single(listing).DetailsPending);
    }

    [Fact]
    public async Task An_index_with_more_entries_than_the_limit_is_trimmed()
    {
        await Cache(maxPrinterEntries: 100).ApplyListingAsync(_printer, [.. Names("file", 25).Select(n => Read(n))], Ct);

        await Cache(maxPrinterEntries: 10).PruneAsync([_printer], Ct);

        using var index = JsonDocument.Parse(await File.ReadAllTextAsync(IndexPath(), Ct));
        Assert.InRange(index.RootElement.GetProperty("entries").GetArrayLength(), 1, 10);
    }

    [Fact]
    public async Task A_thumbnail_larger_than_a_picture_may_be_is_not_cached()
    {
        var cache = Cache();
        await ReadOnceAsync(cache, "a.3mf");

        await cache.StoreThumbnailAsync(_printer, "a.3mf", Thumbnail(new byte[PrinterJobPictures.MaxPictureBytes + 1]), Ct);

        Assert.Equal(0, ThumbnailBytesOnDisk(PrinterFolder()));
        Assert.Null(await cache.GetThumbnailAsync(_printer, "a.3mf", Ct));
    }

    [Fact]
    public async Task Details_with_a_number_that_is_not_finite_do_not_fail_the_cache()
    {
        var other = Guid.NewGuid();
        var cache = Cache();
        await cache.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct);

        await cache.StoreDetailsAsync(
            _printer, [Read("a.3mf") with { EstimatedTimeSeconds = double.PositiveInfinity }], Ct);

        Assert.Single(await cache.ApplyListingAsync(_printer, [Listed("a.3mf")], Ct));
        Assert.Single(await cache.ApplyListingAsync(other, [Read("b.3mf")], Ct));
        await cache.PruneAsync([_printer, other], Ct);
        var listing = await Cache().ApplyListingAsync(other, [Listed("b.3mf")], Ct);
        Assert.False(Assert.Single(listing).DetailsPending);
    }

    [Fact]
    public async Task Details_with_a_number_that_is_not_finite_are_asked_for_again()
    {
        var cache = Cache();
        await cache.ApplyListingAsync(_printer, [Listed("a.3mf"), Listed("b.3mf")], Ct);
        await cache.StoreDetailsAsync(
            _printer, [Read("a.3mf") with { EstimatedTimeSeconds = double.PositiveInfinity }, Read("b.3mf")], Ct);

        var listing = await cache.ApplyListingAsync(_printer, [Listed("a.3mf"), Listed("b.3mf")], Ct);

        Assert.Equal(["a.3mf"], listing.Where(f => f.DetailsPending).Select(f => f.FileName));
        Assert.Equal(["b.3mf"], await CachedAsync(["a.3mf", "b.3mf"]));
    }

    [Fact]
    public async Task A_name_listed_twice_does_not_take_the_index_past_its_limit()
    {
        // Its name is saved once with a thumbnail only, which fits, and twice with details, which does not.
        var name = new string('a', (int)(PrinterFileCache.MaxPrinterIndexBytes / 2) + 1000);
        var cache = Cache();
        await cache.ApplyListingAsync(_printer, [Listed(name)], Ct);
        await cache.StoreThumbnailAsync(_printer, name, Thumbnail(Png), Ct);

        await cache.ApplyListingAsync(_printer, [Read(name), Read(name, size: 2000)], Ct);

        Assert.InRange(new FileInfo(IndexPath()).Length, 1, PrinterFileCache.MaxPrinterIndexBytes);
    }

    [Fact]
    public async Task A_thumbnail_that_could_not_be_deleted_is_deleted_by_the_next_cleanup()
    {
        var cache = Cache(maxPrinterEntries: 1);
        await ReadOnceAsync(cache, "gone.3mf", thumbnail: Png);
        await using (File.OpenRead(Assert.Single(Directory.GetFiles(PrinterFolder(), "*.img"))))
        {
            await ReadOnceAsync(cache, "kept.3mf"); // Windows does not delete an open file.
        }

        await cache.StoreThumbnailAsync(_printer, "kept.3mf", Thumbnail(Png), Ct);
        await cache.PruneAsync([_printer], Ct);

        Assert.Equal(Png.Length, ThumbnailBytesOnDisk(PrinterFolder()));
        Assert.NotNull(await cache.GetThumbnailAsync(_printer, "kept.3mf", Ct));
    }

    [Theory]
    [InlineData("0.img", "1.img")]
    [InlineData("1.img", "0.img")]
    public async Task A_leftover_thumbnail_in_use_does_not_keep_the_other_ones(string inUse, string other)
    {
        var cache = Cache();
        await ReadOnceAsync(cache, "a.3mf", thumbnail: Png);
        await File.WriteAllBytesAsync(Path.Combine(PrinterFolder(), inUse), Png, Ct);
        await File.WriteAllBytesAsync(Path.Combine(PrinterFolder(), other), Png, Ct);

        await using (File.OpenRead(Path.Combine(PrinterFolder(), inUse)))
        {
            await cache.PruneAsync([_printer], Ct);
        }

        Assert.False(File.Exists(Path.Combine(PrinterFolder(), other)));
        Assert.NotNull(await cache.GetThumbnailAsync(_printer, "a.3mf", Ct));
    }

    // As the file picker does: the listing first, then the details of the files that lack them, a few at a time.
    private async Task RefreshAsync(PrinterFileCache cache, IReadOnlyList<string> names)
    {
        var listing = await cache.ApplyListingAsync(_printer, [.. names.Select(n => Listed(n))], Ct);
        foreach (var batch in listing.Where(f => f.DetailsPending).Chunk(8))
        {
            _time.Now = _time.Now.AddMinutes(1);
            await cache.StoreDetailsAsync(_printer, [.. batch.Select(f => Read(f.FileName))], Ct);
        }
    }

    private static List<string> Names(string prefix, int count) =>
        [.. Enumerable.Range(0, count).Select(i => $"{prefix}-{i:D2}.3mf")];

    // The names a restarted agent answers from the cache.
    private async Task<List<string>> CachedAsync(IReadOnlyList<string> names)
    {
        var listing = await Cache().ApplyListingAsync(_printer, [.. names.Select(n => Listed(n))], Ct);
        return [.. listing.Where(f => !f.DetailsPending).Select(f => f.FileName)];
    }

    private static long ThumbnailBytesOnDisk(string folder) =>
        Directory.Exists(folder)
            ? new DirectoryInfo(folder).EnumerateFiles("*.img", SearchOption.AllDirectories).Sum(f => f.Length)
            : 0;

    // A write after this is seen by the file's time, however coarse the file system's clock is.
    private DateTime MarkIndexAsOld()
    {
        var old = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(IndexPath(), old);
        return old;
    }

    private string IndexPath() => Path.Combine(PrinterFolder(), "index.json");

    private string PrinterFolder() => Path.Combine(_root, _printer.ToString("N"));
}
