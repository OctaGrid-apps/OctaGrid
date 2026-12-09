using Microsoft.EntityFrameworkCore;
using OctaGrid.Data.Models;

namespace OctaGrid.Application.Tests;

/// <summary>
/// Times on SQLite are stored as UTC ticks, so queries compare and order them as instants in SQL, whatever offset a
/// value or a parameter carries.
/// </summary>
public sealed class SqliteTimestampTests : IDisposable
{
    private readonly AgentLinkFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Guid> AddJob(Guid printerId, DateTimeOffset startedAt)
    {
        await using var context = _fixture.NewContext();
        var job = PrintJob.Start(_fixture.WorkspaceId, printerId, "Printer", "part.gcode", startedAt);
        // Ended, because a printer has at most one running job.
        job.Finish(PrintJobOutcome.Completed, startedAt.AddMinutes(30));
        context.PrintJobs.Add(job);
        await context.SaveChangesAsync(Token);
        return job.Id;
    }

    [Fact]
    public void Every_timestamp_is_stored_as_an_integer()
    {
        using var context = _fixture.NewContext();

        var timestamps = context.Model.GetEntityTypes()
            .SelectMany(t => t.GetProperties())
            .Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(DateTimeOffset))
            .ToList();

        Assert.NotEmpty(timestamps);
        Assert.All(timestamps, p => Assert.Equal("INTEGER", p.GetRelationalTypeMapping().StoreType));
    }

    [Fact]
    public async Task A_time_range_filters_and_orders_by_instant_across_offsets()
    {
        var printer = await _fixture.CreatePrinter();
        // Wall-clock order is the reverse of the instants': 09:00-05:00 is the latest, 11:30+03:00 the earliest.
        var tenUtc = await AddJob(printer.Id, new DateTimeOffset(2026, 11, 21, 10, 0, 0, TimeSpan.Zero));
        await AddJob(printer.Id, new DateTimeOffset(2026, 11, 21, 11, 30, 0, TimeSpan.FromHours(3)));
        var twoPmUtc = await AddJob(printer.Id, new DateTimeOffset(2026, 11, 21, 9, 0, 0, TimeSpan.FromHours(-5)));
        var from = new DateTimeOffset(2026, 11, 21, 14, 0, 0, TimeSpan.FromHours(5)); // 09:00 UTC

        await using var context = _fixture.NewContext();
        var found = await context.PrintJobs
            .Where(j => j.StartedAt >= from)
            .OrderBy(j => j.StartedAt)
            .Select(j => j.Id)
            .ToListAsync(Token);

        Assert.Equal([tenUtc, twoPmUtc], found);
    }

    [Fact]
    public async Task A_timestamp_reads_back_as_the_same_instant_in_UTC_at_full_precision()
    {
        var printer = await _fixture.CreatePrinter();
        var startedAt = new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.FromHours(2)).AddTicks(1_234_567);
        var id = await AddJob(printer.Id, startedAt);

        await using var context = _fixture.NewContext();
        var read = await context.PrintJobs.Where(j => j.Id == id).Select(j => j.StartedAt).SingleAsync(Token);

        Assert.Equal(startedAt.UtcTicks, read.UtcTicks);
        Assert.Equal(TimeSpan.Zero, read.Offset);
    }
}
