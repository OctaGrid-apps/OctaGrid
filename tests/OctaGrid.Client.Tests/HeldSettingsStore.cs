using System.Threading.Channels;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.Tests;

/// <summary>A settings store whose saves each wait until the test completes them, and end when the update is cancelled.</summary>
internal sealed class HeldSettingsStore : InMemorySettingsStore
{
    private readonly Channel<TaskCompletionSource> _saves = Channel.CreateUnbounded<TaskCompletionSource>();

    public HeldSettingsStore(ClientSettings? initial = null)
        : base(initial)
    {
    }

    public async Task<TaskCompletionSource> NextSaveAsync() => await _saves.Reader.ReadAsync(TestContext.Current.CancellationToken);

    // Returns once every update asked for so far has finished: its own one runs only after them.
    public Task Idle() => UpdateAsync(s => s, TestContext.Current.CancellationToken);

    protected override Task PersistAsync(ClientSettings settings, CancellationToken cancellationToken)
    {
        var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _saves.Writer.TryWrite(save);
        return save.Task.WaitAsync(cancellationToken);
    }
}
