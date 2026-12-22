using OctaGrid.Client.Contracts;

namespace OctaGrid.Client.Local;

/// <summary>
/// Keeps the app from exiting before the user's changes that are being saved off the UI thread are stored. A runtime of
/// its own, so that they are waited for also when <see cref="LocalClientRuntime"/> has already failed.
/// </summary>
internal sealed class LocalSavesRuntime : IClientRuntime
{
    private readonly LocalCalls _calls;

    public LocalSavesRuntime(LocalCalls calls)
    {
        _calls = calls;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await _calls.WhenSavedAsync();
    }
}
