namespace OctaGrid.Client.Services;

/// <summary>Loads something for each row of a list, such as its picture, a few at a time.</summary>
internal static class LimitedLoads
{
    /// <summary>How many pictures are asked of the backend at once.</summary>
    public const int Pictures = 6;

    /// <summary>
    /// Runs <paramref name="load"/> for every item, started in their order and at most <paramref name="atOnce"/> at a
    /// time, on the caller's synchronization context. Cancelling starts no more and does not throw.
    /// </summary>
    /// <param name="load">Handles its own failures, including its cancellation.</param>
    public static async Task RunAsync<T>(IEnumerable<T> items, int atOnce, Func<T, Task> load, CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(atOnce);
        await Task.WhenAll(items.Select(async item =>
        {
            try
            {
                await gate.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                // A cancelled load can pass its slot to a waiter before the waiter sees the cancellation.
                if (!cancellationToken.IsCancellationRequested)
                {
                    await load(item);
                }
            }
            finally
            {
                gate.Release();
            }
        }));
    }
}
