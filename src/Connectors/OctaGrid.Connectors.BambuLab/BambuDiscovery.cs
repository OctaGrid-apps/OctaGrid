using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// Keeps the address each Bambu printer last announced on the LAN (<see cref="BambuSsdp"/>), so a session can find its
/// printer again after the printer got a new address. One per connector, shared by its sessions; it listens only while
/// a session or a scan holds a lease from <see cref="Listen"/>.
/// </summary>
internal sealed class BambuDiscovery
{
    // Announcements are unauthenticated, so what they can make this keep is bounded.
    internal const int MaxPrinters = 256;

    // The longest a scan runs, whatever the caller asked for.
    internal static readonly TimeSpan MaxScanTime = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private readonly ILogger _logger;
    private readonly int _port;
    private readonly ConcurrentDictionary<string, Seen> _seen = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;
    private CancellationTokenSource? _listening;
    private int _leases;

    public BambuDiscovery(ILogger? logger = null, TimeProvider? time = null, int port = BambuSsdp.Port)
    {
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _port = port;
    }

    private event Action<BambuAnnouncement>? Announced;

    /// <summary>Listens for announcements until every lease is disposed.</summary>
    public IDisposable Listen()
    {
        lock (_gate)
        {
            if (_leases++ == 0)
            {
                _listening = new CancellationTokenSource();
                _ = ListenAsync(_listening);
            }
        }

        return new Lease(this);
    }

    /// <summary>The address the printer with this serial number announced, while the announcement holds.</summary>
    public bool TryGetAddress(string serial, out IPAddress address)
    {
        if (_seen.TryGetValue(serial, out var seen) && seen.Until > _time.GetUtcNow())
        {
            address = seen.Announcement.Address;
            return true;
        }

        address = IPAddress.None;
        return false;
    }

    /// <summary>
    /// Yields each printer once: those whose announcement still holds at once, then the others as they announce
    /// themselves, until <paramref name="timeout"/> has passed, at most <see cref="MaxScanTime"/>; a negative timeout
    /// yields only the printers already known. Listens while it runs.
    /// </summary>
    public async IAsyncEnumerable<BambuAnnouncement> ScanAsync(TimeSpan timeout, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var arrived = Channel.CreateBounded<BambuAnnouncement>(new BoundedChannelOptions(MaxPrinters)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
        });
        void OnAnnounced(BambuAnnouncement announcement) => arrived.Writer.TryWrite(announcement);

        // Subscribed before the current list is read, so a printer that announces itself in between is not missed.
        Announced += OnAnnounced;
        try
        {
            using var lease = Listen();
            using var timedOut = new CancellationTokenSource(Bounded(timeout), _time);
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(timedOut.Token, cancellationToken);
            var yielded = new HashSet<string>(StringComparer.Ordinal);
            var now = _time.GetUtcNow();
            foreach (var seen in _seen.Values.Where(s => s.Until > now))
            {
                if (yielded.Add(seen.Announcement.Serial))
                {
                    yield return seen.Announcement;
                }
            }

            while (true)
            {
                BambuAnnouncement next;
                try
                {
                    next = await arrived.Reader.ReadAsync(ended.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    yield break;
                }

                if (yielded.Add(next.Serial))
                {
                    yield return next;
                }
            }
        }
        finally
        {
            Announced -= OnAnnounced;
        }
    }

    // A negative or infinite timeout, or one too long for a timer, would throw or never end.
    private static TimeSpan Bounded(TimeSpan timeout) =>
        timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout > MaxScanTime ? MaxScanTime : timeout;

    /// <summary>Takes in an announcement that <see cref="BambuSsdp.TryParse"/> read.</summary>
    internal void Observe(BambuAnnouncement announcement)
    {
        var now = _time.GetUtcNow();
        if (!_seen.ContainsKey(announcement.Serial) && _seen.Count >= MaxPrinters)
        {
            foreach (var expired in _seen.Where(s => s.Value.Until <= now))
            {
                _seen.TryRemove(expired);
            }

            if (_seen.Count >= MaxPrinters)
            {
                return;
            }
        }

        var previous = _seen.TryGetValue(announcement.Serial, out var seen) ? seen.Announcement.Address : null;
        _seen[announcement.Serial] = new Seen(announcement, now + announcement.MaxAge);
        if (!announcement.Address.Equals(previous))
        {
            _logger.LogDebug("Bambu printer {SerialNumber} announced itself at {Address}", announcement.Serial, announcement.Address);
        }

        Announced?.Invoke(announcement);
    }

    private void Release()
    {
        lock (_gate)
        {
            if (--_leases == 0)
            {
                _listening?.Cancel();
                _listening = null;
            }
        }
    }

    private async Task ListenAsync(CancellationTokenSource listening)
    {
        var ct = listening.Token;
        var delay = MinRetryDelay;
        var failures = 0;
        try
        {
            // The port may be taken, or the network not up yet: keep trying for as long as someone listens.
            while (true)
            {
                try
                {
                    await ReceiveAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    if (failures++ == 0)
                    {
                        _logger.LogWarning(ex, "Cannot listen for Bambu printer announcements on UDP port {Port}; trying again every {DelaySeconds}s at most. Until then, a printer that gets a new address is not found again",
                            _port, MaxRetryDelay.TotalSeconds);
                    }
                    else
                    {
                        _logger.LogDebug(ex, "Listening for Bambu printer announcements on UDP port {Port} failed again", _port);
                    }
                }

                await Task.Delay(delay, _time, ct).ConfigureAwait(false);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRetryDelay.Ticks));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            listening.Dispose();
        }
    }

    private async Task ReceiveAsync(CancellationToken ct)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        // Bambu Studio, or another OctaGrid agent, may listen on the same port on this machine.
        udp.ExclusiveAddressUse = false;
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, _port));
        _logger.LogDebug("Listening for Bambu printer announcements on UDP port {Port}", _port);

        while (true)
        {
            var received = await udp.ReceiveAsync(ct).ConfigureAwait(false);
            if (BambuSsdp.TryParse(received.Buffer, received.RemoteEndPoint.Address, out var announcement))
            {
                Observe(announcement);
            }
        }
    }

    private sealed record Seen(BambuAnnouncement Announcement, DateTimeOffset Until);

    private sealed class Lease : IDisposable
    {
        private readonly BambuDiscovery _owner;
        private int _disposed;

        public Lease(BambuDiscovery owner)
        {
            _owner = owner;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.Release();
            }
        }
    }
}
