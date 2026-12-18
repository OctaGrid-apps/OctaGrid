using System.Runtime.CompilerServices;
using OctaGrid.Agent.Core.Connectors;
using OctaGrid.Agent.Core.Extensions;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Agent.Core.Tests;

/// <summary>Looking for printers on the agent's network with the connectors that can.</summary>
public class AgentPrinterDiscoveryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DiscoveredPrinter Found(string connectorId, string name) =>
        new(connectorId, name, "10.0.0.5", null, new Dictionary<string, string> { ["url"] = "10.0.0.5" });

    private static (AgentWorker Worker, ExtensionManager Extensions) Worker(TimeProvider? time, params IConnector[] connectors)
    {
        var registry = new ConnectorRegistry();
        foreach (var connector in connectors)
        {
            registry.Add(connector);
        }

        var extensions = new ExtensionManager(registry, new InMemoryStateStore());
        return (new AgentWorker(extensions, timeProvider: time), extensions);
    }

    [Fact]
    public async Task Each_enabled_connector_that_can_scan_is_asked_and_its_printers_are_attributed_to_it()
    {
        var bambu = new DiscoveringConnector("acme.bambu", (_, _) => Yield(Found("acme.bambu", "X1"), Found("acme.bambu", "P2S")));
        var liar = new DiscoveringConnector("acme.liar", (_, _) => Yield(Found("acme.bambu", "Not mine")));
        var off = new DiscoveringConnector("acme.off", (_, _) => Yield(Found("acme.off", "Hidden")));
        var (worker, extensions) = Worker(null, bambu, liar, off, new FakeConnector("acme.plain", _ => new MinimalSession()));
        extensions.SetEnabled("acme.off", false);

        var found = await worker.DiscoverPrintersAsync(Ct);

        Assert.Equal(
            [("acme.bambu", "X1"), ("acme.bambu", "P2S"), ("acme.liar", "Not mine")],
            found.Select(p => (p.ConnectorId, p.Name)).ToArray());
        Assert.Equal(0, off.Scans);
        Assert.Equal(AgentWorker.DiscoveryTime, bambu.LastOptions!.Timeout);
    }

    [Fact]
    public async Task A_scan_that_fails_keeps_what_it_found_and_does_not_stop_the_others()
    {
        var failing = new DiscoveringConnector("acme.failing", (_, _) => FailAfter(Found("acme.failing", "Before the failure")));
        var working = new DiscoveringConnector("acme.working", (_, _) => Yield(Found("acme.working", "Fine")));
        var (worker, _) = Worker(null, failing, working);

        var found = await worker.DiscoverPrintersAsync(Ct);

        Assert.Equal(["Before the failure", "Fine"], found.Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task A_found_printer_without_a_name_address_or_settings_is_left_out()
    {
        var sloppy = new DiscoveringConnector("acme.sloppy", (_, _) => Yield(
            new DiscoveredPrinter("acme.sloppy", null!, "10.0.0.6", null, new Dictionary<string, string>()),
            new DiscoveredPrinter("acme.sloppy", "No address", " ", null, new Dictionary<string, string>()),
            new DiscoveredPrinter("acme.sloppy", "No settings", "10.0.0.7", null, null!),
            null!,
            Found("acme.sloppy", "Fine")));
        var (worker, _) = Worker(null, sloppy);

        var found = await worker.DiscoverPrintersAsync(Ct);

        Assert.Equal("Fine", Assert.Single(found).Name);
    }

    [Fact]
    public async Task A_scan_that_does_not_stop_when_its_time_is_up_is_stopped_with_what_it_found()
    {
        var time = new TimerTime();
        var endless = new DiscoveringConnector("acme.endless", (_, ct) => Endless(Found("acme.endless", "First"), ct));
        var (worker, _) = Worker(time, endless);

        var discovering = worker.DiscoverPrintersAsync(Ct);
        await endless.Yielded.WaitAsync(Ct);
        time.Advance(AgentWorker.DiscoveryTime + TimeSpan.FromSeconds(2));

        Assert.Equal("First", Assert.Single(await discovering).Name);
    }

    [Fact]
    public async Task A_connector_that_finds_too_many_printers_adds_only_the_first_ones()
    {
        var flood = new DiscoveringConnector("acme.flood", (_, _) =>
            Yield(Enumerable.Range(0, AgentWorker.MaxDiscoveredPerConnector + 50).Select(i => Found("acme.flood", $"P{i}")).ToArray()));
        var (worker, _) = Worker(null, flood);

        var found = await worker.DiscoverPrintersAsync(Ct);

        Assert.Equal(AgentWorker.MaxDiscoveredPerConnector, found.Count);
    }

#pragma warning disable CS1998 // Async iterators that yield without awaiting stand in for scans that find printers at once.
    private static async IAsyncEnumerable<DiscoveredPrinter> Yield(params DiscoveredPrinter[] printers)
    {
        foreach (var printer in printers)
        {
            yield return printer;
        }
    }

    private static async IAsyncEnumerable<DiscoveredPrinter> FailAfter(DiscoveredPrinter printer)
    {
        yield return printer;
        throw new InvalidOperationException("The network went away.");
    }
#pragma warning restore CS1998

    // Ignores the timeout it was given, as a badly written extension might, and stops only when cancelled.
    private static async IAsyncEnumerable<DiscoveredPrinter> Endless(DiscoveredPrinter printer, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return printer;
        await Task.Delay(Timeout.Infinite, ct);
    }

    private sealed class DiscoveringConnector : IConnector, IPrinterDiscovery
    {
        private readonly Func<DiscoveryOptions, CancellationToken, IAsyncEnumerable<DiscoveredPrinter>> _scan;
        private readonly TaskCompletionSource _yielded = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public DiscoveringConnector(string id, Func<DiscoveryOptions, CancellationToken, IAsyncEnumerable<DiscoveredPrinter>> scan)
        {
            _scan = scan;
            Descriptor = new ConnectorDescriptor(id, id, "1.0.0", "Tests", ConnectorCapabilities.Discovery, []);
        }

        public ConnectorDescriptor Descriptor { get; }

        public int Scans { get; private set; }

        public DiscoveryOptions? LastOptions { get; private set; }

        /// <summary>Completes when the scan yielded its first printer.</summary>
        public Task Yielded => _yielded.Task;

        public IPrinterSession CreateSession(PrinterProfile profile, IConnectorContext context) => new MinimalSession();

        public async IAsyncEnumerable<DiscoveredPrinter> ScanAsync(DiscoveryOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Scans++;
            LastOptions = options;
            await foreach (var printer in _scan(options, cancellationToken).WithCancellation(cancellationToken))
            {
                yield return printer;
                _yielded.TrySetResult();
            }
        }
    }

    /// <summary>A clock whose timers fire only when the test moves it on.</summary>
    private sealed class TimerTime : TimeProvider
    {
        private readonly List<Timer> _timers = [];
        private DateTimeOffset _now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            lock (_timers)
            {
                return _now;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            List<Timer> due;
            lock (_timers)
            {
                _now += by;
                due = _timers.Where(t => t.Due <= _now).ToList();
                foreach (var timer in due)
                {
                    _timers.Remove(timer);
                }
            }

            foreach (var timer in due)
            {
                timer.Fire();
            }
        }

        private sealed class Timer : ITimer
        {
            private readonly TimerCallback _callback;
            private readonly TimerTime _owner;
            private readonly object? _state;

            public Timer(TimerTime owner, TimerCallback callback, object? state)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
            }

            public DateTimeOffset Due { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (_owner._timers)
                {
                    _owner._timers.Remove(this);
                    if (dueTime != Timeout.InfiniteTimeSpan)
                    {
                        Due = _owner._now + dueTime;
                        _owner._timers.Add(this);
                    }
                }

                return true;
            }

            public void Fire() => _callback(_state);

            public void Dispose() => Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
