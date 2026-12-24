using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Application.Events;
using OctaGrid.Data.Events;
using OctaGrid.Data.Models;
using OctaGrid.Testing;

namespace OctaGrid.Application.Tests;

/// <summary>Delivered events leave the outbox after the retention; events that wait or were given up never do.</summary>
public sealed class OutboxExpiryTests : IDisposable
{
    private readonly AgentLinkFixture _fixture = new();
    private readonly ManualTimeProvider _time = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_events_delivered_longer_ago_than_the_retention_are_deleted()
    {
        var now = _time.GetUtcNow();
        await Add(m => m.MarkProcessed(now - OutboxExpiry.Retention - TimeSpan.FromSeconds(1)));
        var recent = await Add(m => m.MarkProcessed(now - OutboxExpiry.Retention + TimeSpan.FromSeconds(1)));
        var waiting = await Add(_ => { });
        var givenUp = await Add(m =>
        {
            for (var i = 0; i < OutboxDispatcher.MaxAttempts; i++)
            {
                m.MarkFailed("Failed");
            }
        });

        await Expiry().ExpireAsync(Token);

        Assert.Equal([recent, waiting, givenUp], await Left());
    }

    [Fact]
    public async Task More_events_than_one_batch_are_deleted_in_one_pass()
    {
        await using (var context = _fixture.NewContext())
        {
            for (var i = 0; i <= OutboxExpiry.BatchSize; i++)
            {
                context.OutboxMessages.Add(Message(m => m.MarkProcessed(_time.GetUtcNow() - OutboxExpiry.Retention * 2)));
            }

            await context.SaveChangesAsync(Token);
        }

        await Expiry().ExpireAsync(Token);

        Assert.Empty(await Left());
    }

    [Fact]
    public async Task The_loop_deletes_at_the_start_and_again_after_each_interval()
    {
        var old = _time.GetUtcNow() - OutboxExpiry.Retention * 2;
        await Add(m => m.MarkProcessed(old));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);

        // Each pass ends by waiting for the next one, so a new timer means the pass is done.
        var firstPass = _time.NextTimerCreated();
        var running = Expiry().RunAsync(stop.Token);
        await firstPass;
        Assert.Empty(await Left());

        await Add(m => m.MarkProcessed(old));
        var secondPass = _time.NextTimerCreated();
        _time.Advance(OutboxExpiry.Interval);
        await secondPass;
        Assert.Empty(await Left());

        await stop.CancelAsync();
        await running;
    }

    private OutboxExpiry Expiry() =>
        new(new ServiceCollection()
            .AddScoped(_ => _fixture.NewContext())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>(), _time);

    private async Task<Guid> Add(Action<OutboxMessage> change)
    {
        var message = Message(change);
        await using var context = _fixture.NewContext();
        context.OutboxMessages.Add(message);
        await context.SaveChangesAsync(Token);
        return message.EventId;
    }

    private async Task<List<Guid>> Left()
    {
        await using var context = _fixture.NewContext();
        return await context.OutboxMessages.OrderBy(m => m.Sequence).Select(m => m.EventId).ToListAsync(Token);
    }

    private static OutboxMessage Message(Action<OutboxMessage> change)
    {
        var message = OutboxMessage.From(new PrintPictureDeleted(Guid.NewGuid(), Guid.NewGuid()));
        change(message);
        return message;
    }
}
