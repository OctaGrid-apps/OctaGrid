using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.Tests;

public class SettingsStoreTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Update_applies_the_change_and_raises_the_event_once()
    {
        var store = new InMemorySettingsStore();
        var raised = new List<ClientSettings>();
        store.SettingsChanged += (_, settings) => raised.Add(settings);

        await store.UpdateAsync(s => s with { AskToSelectClientMode = true }, Token);

        Assert.True(store.ClientSettings.AskToSelectClientMode);
        Assert.Equal(store.ClientSettings, Assert.Single(raised));
    }

    [Fact]
    public async Task Update_that_changes_nothing_raises_no_event()
    {
        var store = new InMemorySettingsStore();
        var raised = 0;
        store.SettingsChanged += (_, _) => raised++;

        await store.UpdateAsync(s => s with { ElementTheme = s.ElementTheme }, Token);

        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task Update_whose_save_fails_keeps_the_previous_settings_and_raises_no_event()
    {
        var store = new HeldSettingsStore();
        var raised = 0;
        store.SettingsChanged += (_, _) => raised++;

        var update = store.UpdateAsync(s => s with { AskToSelectClientMode = true }, Token);
        (await store.NextSaveAsync()).SetException(new IOException("Disk full."));

        await Assert.ThrowsAsync<IOException>(() => update);
        Assert.False(store.ClientSettings.AskToSelectClientMode);
        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task Update_cancelled_while_saving_keeps_the_previous_settings()
    {
        var store = new HeldSettingsStore();
        using var cancel = new CancellationTokenSource();

        var update = store.UpdateAsync(s => s with { AskToSelectClientMode = true }, cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => update);
        Assert.False(store.ClientSettings.AskToSelectClientMode);
    }

    [Fact]
    public async Task Updates_asked_for_while_one_is_saving_apply_in_order_each_to_the_one_before()
    {
        var store = new HeldSettingsStore();
        var raised = new List<ClientSettings>();
        store.SettingsChanged += (_, settings) => raised.Add(settings);

        var first = store.UpdateAsync(s => s with { ShownChartSeries = [.. s.ShownChartSeries, "a"] }, Token);
        var second = store.UpdateAsync(s => s with { ShownChartSeries = [.. s.ShownChartSeries, "b"] }, Token);

        (await store.NextSaveAsync()).SetResult();
        await first;
        (await store.NextSaveAsync()).SetResult();
        await second;

        Assert.Equal(["a", "b"], store.ClientSettings.ShownChartSeries);
        Assert.Equal([["a"], ["a", "b"]], raised.Select(s => s.ShownChartSeries));
    }

    [Fact]
    public async Task A_started_update_that_fails_is_logged_and_changes_nothing()
    {
        var store = new HeldSettingsStore();
        var logger = new RecordingLogger();

        store.StartUpdate(s => s with { AskToSelectClientMode = true }, logger);
        (await store.NextSaveAsync()).SetException(new IOException("Disk full."));
        await store.Idle();

        Assert.False(store.ClientSettings.AskToSelectClientMode);
        Assert.IsType<IOException>(Assert.Single(logger.Errors));
    }

    [Fact]
    public async Task Startup_settings_keep_the_values_from_launch()
    {
        var store = new InMemorySettingsStore();

        await store.UpdateAsync(s => s with { Mode = ClientMode.Remote }, Token);

        Assert.Equal(ClientMode.Remote, store.ClientSettings.Mode);
        Assert.Equal(ClientMode.Undefined, store.StartupSettings.Mode);
    }
}

// Each save waits until the test completes it, and ends when the update is cancelled.
file sealed class HeldSettingsStore : InMemorySettingsStore
{
    private readonly Channel<TaskCompletionSource> _saves = Channel.CreateUnbounded<TaskCompletionSource>();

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

file sealed class RecordingLogger : ILogger
{
    public List<Exception?> Errors { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (logLevel == LogLevel.Error)
        {
            Errors.Add(exception);
        }
    }
}
