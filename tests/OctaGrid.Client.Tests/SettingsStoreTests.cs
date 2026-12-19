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

        Assert.IsType<IOException>(await logger.FirstErrorAsync());
        Assert.False(store.ClientSettings.AskToSelectClientMode);
    }

    [Fact]
    public async Task A_change_shows_at_once_and_one_whose_save_fails_is_taken_back_while_later_ones_stay()
    {
        var store = new HeldSettingsStore();

        var first = store.UpdateAsync(s => s with { AskToSelectClientMode = true }, Token);
        var second = store.UpdateAsync(s => s with { CloseToTray = false }, Token);
        Assert.True(store.ClientSettings.AskToSelectClientMode);
        Assert.False(store.ClientSettings.CloseToTray);

        (await store.NextSaveAsync()).SetException(new IOException("Disk full."));
        await Assert.ThrowsAsync<IOException>(() => first);
        Assert.False(store.ClientSettings.AskToSelectClientMode);
        Assert.False(store.ClientSettings.CloseToTray);

        (await store.NextSaveAsync()).SetResult();
        await second;
        Assert.Equal(new ClientSettings { CloseToTray = false }, store.ClientSettings);
    }

    [Fact]
    public async Task A_change_taken_back_is_announced_with_the_settings_as_they_are_now()
    {
        var store = new HeldSettingsStore();
        var takenBack = new List<ClientSettings>();
        store.ChangeTakenBack += (_, settings) => takenBack.Add(settings);
        var saved = 0;
        store.SettingsChanged += (_, _) => saved++;

        var first = store.UpdateAsync(s => s with { IsExpertMode = true }, Token);
        var second = store.UpdateAsync(s => s with { CloseToTray = false }, Token);
        (await store.NextSaveAsync()).SetException(new IOException("Disk full."));
        await Assert.ThrowsAsync<IOException>(() => first);

        Assert.Equal([new ClientSettings { CloseToTray = false }], takenBack);
        Assert.Equal(0, saved);

        (await store.NextSaveAsync()).SetResult();
        await second;
        Assert.Single(takenBack);
    }

    [Fact]
    public async Task A_change_taken_back_is_announced_even_when_a_later_change_already_set_the_same_value()
    {
        var store = new HeldSettingsStore();
        var takenBack = new List<ClientSettings>();
        store.ChangeTakenBack += (_, settings) => takenBack.Add(settings);

        var on = store.UpdateAsync(s => s with { IsExpertMode = true }, Token);
        var off = store.UpdateAsync(s => s with { IsExpertMode = false }, Token);
        (await store.NextSaveAsync()).SetException(new IOException("Disk full."));
        await Assert.ThrowsAsync<IOException>(() => on);
        await off;

        Assert.Equal([new ClientSettings()], takenBack);
    }

    [Fact]
    public async Task Waiting_for_the_saves_ends_once_every_change_asked_for_is_saved_or_failed()
    {
        var store = new HeldSettingsStore();
        var first = store.UpdateAsync(s => s with { IsExpertMode = true }, Token);
        var second = store.UpdateAsync(s => s with { CloseToTray = false }, Token);

        var saved = store.WhenSavedAsync(Token);
        (await store.NextSaveAsync()).SetException(new IOException("Disk full."));
        await Assert.ThrowsAsync<IOException>(() => first);
        Assert.False(saved.IsCompleted);

        (await store.NextSaveAsync()).SetResult();
        await second;
        await saved.WaitAsync(Token);
        Assert.False(store.ClientSettings.CloseToTray);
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

file sealed class RecordingLogger : ILogger
{
    private readonly TaskCompletionSource<Exception?> _firstError = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<Exception?> FirstErrorAsync() => _firstError.Task.WaitAsync(TestContext.Current.CancellationToken);

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (logLevel == LogLevel.Error)
        {
            _firstError.TrySetResult(exception);
        }
    }
}
