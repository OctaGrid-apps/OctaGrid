using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Events;
using OctaGrid.Data;

namespace OctaGrid.Application.Tests;

/// <summary>Every host gets all of the backend's background work from <see cref="BackendRuntime"/>, without listing it.</summary>
public sealed class BackendRuntimeTests : IDisposable
{
    private readonly AgentLinkFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Everything_in_the_application_layer_that_runs_until_cancelled_is_registered()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAgentLink>(_fixture.Link);
        services.AddOctaGridApplication();
        await using var provider = services.BuildServiceProvider();

        var registered = provider.GetServices<IBackendLoop>().Select(l => l.GetType().Name).Order();

        // Found by their method, so a loop that does not implement IBackendLoop is noticed too.
        var loops = typeof(BackendRuntime).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.GetMethod("RunAsync", [typeof(CancellationToken)])?.ReturnType == typeof(Task))
            .Except([typeof(BackendRuntime), typeof(PrinterStateRecorder)])
            .Select(t => t.Name)
            .Order();
        Assert.Equal(loops, registered);
        Assert.Contains(nameof(OutboxDispatcher), registered);
    }

    [Fact]
    public async Task A_registered_loop_is_the_instance_that_is_handed_work()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAgentLink>(_fixture.Link);
        services.AddOctaGridApplication();
        await using var provider = services.BuildServiceProvider();

        Assert.Same(provider.GetRequiredService<OutboxDispatcher>(), provider.GetServices<IBackendLoop>().OfType<OutboxDispatcher>().Single());
        Assert.Same(provider.GetRequiredService<IOutboxSignal>(), provider.GetRequiredService<OutboxDispatcher>());
    }

    [Fact]
    public async Task Running_runs_every_loop_and_returns_once_all_have_stopped()
    {
        var first = new HeldLoop();
        var second = new HeldLoop();
        var runtime = Runtime(first, second);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var listening = runtime.Listen();

        var running = runtime.RunAsync(stop.Token);
        Assert.True(first.Started && second.Started);

        await stop.CancelAsync();
        first.Finish.SetResult();
        Assert.False(running.IsCompleted);
        second.Finish.SetResult();
        await running;
    }

    [Fact]
    public async Task Running_without_listening_first_is_refused_before_anything_runs()
    {
        var loop = new HeldLoop();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Runtime(loop).RunAsync(TestContext.Current.CancellationToken));

        Assert.False(loop.Started);
    }

    private BackendRuntime Runtime(params IBackendLoop[] loops) =>
        new(loops, new PrinterStateRecorder(_fixture.Link, new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), _fixture.Connectors, new NoClients()));

    /// <summary>Stops only when the test lets it, as a loop that finishes what it is doing.</summary>
    private sealed class HeldLoop : IBackendLoop
    {
        public TaskCompletionSource Finish { get; } = new();

        public bool Started { get; private set; }

        public Task RunAsync(CancellationToken cancellationToken)
        {
            Started = true;
            return Finish.Task;
        }
    }
}
