using OctaGrid.Client.Contracts;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.Tests;

/// <summary>The host starts the mode's runtimes and, on stop, waits for them before the app goes away.</summary>
public sealed class ClientRuntimeHostTests
{
    private static readonly TimeSpan Patient = TimeSpan.FromMinutes(1);

    [Fact]
    public async Task Stopping_waits_until_every_runtime_has_cleaned_up()
    {
        var runtime = new CleaningRuntime();
        var host = new ClientRuntimeHost([runtime]);
        host.Start();
        await runtime.Running.WaitAsync(TestContext.Current.CancellationToken);

        var stopping = host.StopAsync(Patient);
        await runtime.Cancelled.WaitAsync(TestContext.Current.CancellationToken);

        Assert.False(stopping.IsCompleted);
        runtime.FinishCleanup();
        await stopping;
        Assert.True(runtime.CleanedUp);
    }

    [Fact]
    public async Task A_runtime_that_fails_neither_stops_the_others_nor_fails_the_stop()
    {
        var failing = new FailingRuntime();
        var other = new CleaningRuntime();
        var host = new ClientRuntimeHost([failing, other]);
        host.Start();
        await other.Running.WaitAsync(TestContext.Current.CancellationToken);

        var stopping = host.StopAsync(Patient);
        other.FinishCleanup();
        await stopping;

        Assert.True(other.CleanedUp);
    }

    [Fact]
    public async Task A_runtime_that_ignores_cancellation_holds_the_stop_only_until_the_timeout()
    {
        var host = new ClientRuntimeHost([new StuckRuntime()]);
        host.Start();

        await host.StopAsync(TimeSpan.Zero);
    }

    [Fact]
    public async Task Stopping_before_starting_returns_at_once()
    {
        var host = new ClientRuntimeHost([new StuckRuntime()]);

        await host.StopAsync(Patient);
    }

    private sealed class CleaningRuntime : IClientRuntime
    {
        private readonly TaskCompletionSource _running = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _cleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Running => _running.Task;

        public Task Cancelled => _cancelled.Task;

        public bool CleanedUp { get; private set; }

        public void FinishCleanup() => _cleanup.SetResult();

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            _running.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            finally
            {
                _cancelled.SetResult();
                await _cleanup.Task;
                CleanedUp = true;
            }
        }
    }

    private sealed class FailingRuntime : IClientRuntime
    {
        public Task StartAsync(CancellationToken cancellationToken) =>
            Task.FromException(new InvalidOperationException("The runtime broke."));
    }

    private sealed class StuckRuntime : IClientRuntime
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, CancellationToken.None);
    }
}
