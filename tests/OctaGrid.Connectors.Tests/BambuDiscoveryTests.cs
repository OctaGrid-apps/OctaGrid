using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using OctaGrid.Connectors.BambuLab;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// Finding Bambu printers by what they announce on the LAN. The announcements were recorded on UDP port 2021 from a
/// P2S, an X1, an H2D and an H2S in LAN mode; their lines end in CRLF and the message in an empty line.
/// </summary>
public class BambuDiscoveryTests
{
    private const string P2s = """
        NOTIFY * HTTP/1.1
        Host: 239.255.255.250:1990
        Server: UPnP/1.0
        Location: 192.168.1.102
        NT: urn:bambulab-com:device:3dprinter:1
        NTS: ssdp:alive
        USN: 22E8BJ620700748
        Cache-Control: max-age=1800
        DevModel.bambu.com: N7
        DevName.bambu.com: 3DP-22E-748 p2s
        DevConnect.bambu.com: lan
        DevBind.bambu.com: free
        Devseclink.bambu.com: secure
        DevInf.bambu.com: wlan0
        DevVersion.bambu.com: 01.02.00.00
        DevCap.bambu.com: 1


        """;

    // The X1 also reports its Wi-Fi signal, and its user gave it a Cyrillic name.
    private const string X1 = """
        NOTIFY * HTTP/1.1
        Host: 239.255.255.250:1990
        Server: UPnP/1.0
        Location: 192.168.1.109
        NT: urn:bambulab-com:device:3dprinter:1
        NTS: ssdp:alive
        USN: 00M09D530300548
        Cache-Control: max-age=1800
        DevModel.bambu.com: BL-P001
        DevName.bambu.com: х1
        DevSignal.bambu.com: -61
        DevConnect.bambu.com: lan
        DevBind.bambu.com: free
        Devseclink.bambu.com: secure
        DevInf.bambu.com: wlan0
        DevVersion.bambu.com: 01.11.02.00
        DevCap.bambu.com: 1


        """;

    private const string H2d = """
        NOTIFY * HTTP/1.1
        Host: 239.255.255.250:1990
        Server: UPnP/1.0
        Location: 192.168.1.115
        NT: urn:bambulab-com:device:3dprinter:1
        NTS: ssdp:alive
        USN: 0948DB5C0700060
        Cache-Control: max-age=1800
        DevModel.bambu.com: O1D
        DevName.bambu.com: H2d
        DevConnect.bambu.com: lan
        DevBind.bambu.com: free
        Devseclink.bambu.com: secure
        DevInf.bambu.com: wlan0
        DevVersion.bambu.com: 01.02.00.00
        DevCap.bambu.com: 1


        """;

    private const string H2s = """
        NOTIFY * HTTP/1.1
        Host: 239.255.255.250:1990
        Server: UPnP/1.0
        Location: 192.168.1.103
        NT: urn:bambulab-com:device:3dprinter:1
        NTS: ssdp:alive
        USN: 0938BJ632801010
        Cache-Control: max-age=1800
        DevModel.bambu.com: O1S
        DevName.bambu.com: 3DP-093-010
        DevConnect.bambu.com: lan
        DevBind.bambu.com: free
        Devseclink.bambu.com: secure
        DevInf.bambu.com: wlan0
        DevVersion.bambu.com: 01.02.00.00
        DevCap.bambu.com: 1


        """;
    private static readonly string[] Expected = ["22E8BJ620700748", "0948DB5C0700060"];

    private static byte[] Datagram(string message) => Encoding.UTF8.GetBytes(message.ReplaceLineEndings("\r\n"));

    private static BambuAnnouncement Parse(string message, string sender)
    {
        Assert.True(BambuSsdp.TryParse(Datagram(message), IPAddress.Parse(sender), out var announcement));
        return announcement;
    }

    private static BambuAnnouncement Announcement(string serial, string address, TimeSpan? maxAge = null) =>
        new(serial, IPAddress.Parse(address), "N7", serial, maxAge ?? TimeSpan.FromMinutes(30));

    [Theory]
    [InlineData(P2s, "192.168.1.102", "22E8BJ620700748", "N7", "3DP-22E-748 p2s")]
    [InlineData(X1, "192.168.1.109", "00M09D530300548", "BL-P001", "х1")]
    [InlineData(H2d, "192.168.1.115", "0948DB5C0700060", "O1D", "H2d")]
    [InlineData(H2s, "192.168.1.103", "0938BJ632801010", "O1S", "3DP-093-010")]
    public void A_recorded_announcement_gives_the_printers_serial_address_model_and_name(
        string message, string sender, string serial, string model, string name)
    {
        var announcement = Parse(message, sender);

        Assert.Equal(serial, announcement.Serial);
        Assert.Equal(IPAddress.Parse(sender), announcement.Address);
        Assert.Equal(model, announcement.Model);
        Assert.Equal(name, announcement.Name);
        Assert.Equal(TimeSpan.FromSeconds(1800), announcement.MaxAge);
    }

    [Fact]
    public void An_announcement_received_on_a_dual_stack_socket_counts_for_its_IPv4_sender()
    {
        var announcement = Parse(P2s, "::ffff:192.168.1.102");

        Assert.Equal(IPAddress.Parse("192.168.1.102"), announcement.Address);
    }

    [Theory]
    [InlineData("Location: 192.168.1.102", "Location: 192.168.1.66")]
    [InlineData("Location: 192.168.1.102", "Location: printer.example.com")]
    [InlineData("NTS: ssdp:alive", "NTS: ssdp:byebye")]
    [InlineData("NT: urn:bambulab-com:device:3dprinter:1", "NT: urn:schemas-upnp-org:device:MediaServer:1")]
    [InlineData("NOTIFY * HTTP/1.1", "M-SEARCH * HTTP/1.1")]
    [InlineData("USN: 22E8BJ620700748", "USN: ../../22E8BJ620700748")]
    [InlineData("USN: 22E8BJ620700748", "USN: ")]
    public void An_announcement_that_is_not_this_printer_saying_where_it_is_is_ignored(string recorded, string changed)
    {
        var datagram = Datagram(P2s.Replace(recorded, changed, StringComparison.Ordinal));

        Assert.False(BambuSsdp.TryParse(datagram, IPAddress.Parse("192.168.1.102"), out _));
    }

    [Fact]
    public void An_oversized_or_undecodable_datagram_is_ignored()
    {
        var oversized = Datagram(P2s.Replace("DevCap.bambu.com: 1", "DevCap.bambu.com: " + new string('1', BambuSsdp.MaxMessageBytes), StringComparison.Ordinal));
        byte[] undecodable = [.. Datagram(P2s), 0xC3, 0x28];

        Assert.False(BambuSsdp.TryParse(oversized, IPAddress.Parse("192.168.1.102"), out _));
        Assert.False(BambuSsdp.TryParse(undecodable, IPAddress.Parse("192.168.1.102"), out _));
    }

    [Fact]
    public void A_name_too_long_or_with_control_characters_is_left_out()
    {
        var longName = Parse(P2s.Replace("3DP-22E-748 p2s", new string('a', 65), StringComparison.Ordinal), "192.168.1.102");
        var bell = Parse(P2s.Replace("3DP-22E-748 p2s", "p2s\a", StringComparison.Ordinal), "192.168.1.102");

        Assert.Null(longName.Name);
        Assert.Null(bell.Name);
        Assert.Equal("22E8BJ620700748", longName.Serial);
    }

    [Fact]
    public void A_printer_is_found_at_the_address_it_announced_last_until_the_announcement_runs_out()
    {
        var time = new ManualTime();
        var discovery = new BambuDiscovery(time: time);

        discovery.Observe(Announcement("22E8BJ620700748", "192.168.1.102", TimeSpan.FromMinutes(30)));
        discovery.Observe(Announcement("22E8BJ620700748", "192.168.1.140", TimeSpan.FromMinutes(30)));

        Assert.True(discovery.TryGetAddress("22E8BJ620700748", out var address));
        Assert.Equal(IPAddress.Parse("192.168.1.140"), address);
        Assert.False(discovery.TryGetAddress("00M09D530300548", out _));

        time.Advance(TimeSpan.FromMinutes(30));
        Assert.False(discovery.TryGetAddress("22E8BJ620700748", out _));
    }

    [Fact]
    public void Announcements_of_more_printers_than_the_limit_are_not_kept_until_older_ones_run_out()
    {
        var time = new ManualTime();
        var discovery = new BambuDiscovery(time: time);
        for (var i = 0; i < BambuDiscovery.MaxPrinters; i++)
        {
            discovery.Observe(Announcement($"SERIAL{i}", "10.0.0.1", TimeSpan.FromMinutes(1)));
        }

        discovery.Observe(Announcement("ONEMORE", "10.0.0.2"));
        Assert.False(discovery.TryGetAddress("ONEMORE", out _));

        time.Advance(TimeSpan.FromMinutes(1));
        discovery.Observe(Announcement("ONEMORE", "10.0.0.2"));
        Assert.True(discovery.TryGetAddress("ONEMORE", out _));
    }

    [Fact]
    public async Task A_scan_yields_each_printer_once_whether_it_was_known_before_or_announces_itself_during_the_scan()
    {
        var discovery = new BambuDiscovery(port: FreeUdpPort());
        discovery.Observe(Parse(P2s, "192.168.1.102"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var found = new List<string>();

        await foreach (var printer in discovery.ScanAsync(TimeSpan.FromMinutes(5), cts.Token).WithCancellation(cts.Token))
        {
            found.Add(printer.Serial);
            if (found.Count == 1)
            {
                discovery.Observe(Parse(P2s, "192.168.1.102"));
                discovery.Observe(Parse(H2d, "192.168.1.115"));
            }
            else
            {
                break;
            }
        }

        Assert.Equal(Expected, found);
    }

    [Fact]
    public async Task A_scan_ends_quietly_when_its_time_is_up()
    {
        var discovery = new BambuDiscovery(port: FreeUdpPort());
        discovery.Observe(Parse(H2d, "192.168.1.115"));

        var found = await discovery.ScanAsync(TimeSpan.FromMilliseconds(1), TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal("0948DB5C0700060", Assert.Single(found).Serial);
    }

    [Fact]
    public async Task An_announcement_received_on_the_port_is_found()
    {
        var port = FreeUdpPort();
        var discovery = new BambuDiscovery(port: port);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var scan = discovery.ScanAsync(TimeSpan.FromMinutes(5), cts.Token).GetAsyncEnumerator(cts.Token);
        var next = scan.MoveNextAsync().AsTask();
        using var printer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var datagram = Datagram(P2s.Replace("192.168.1.102", "127.0.0.1", StringComparison.Ordinal));

        // Like a printer, it repeats the announcement, so one sent before the listener is bound is not missed.
        while (!next.IsCompleted)
        {
            await printer.SendAsync(datagram, new IPEndPoint(IPAddress.Loopback, port), cts.Token);
            await Task.WhenAny(next, Task.Delay(50, cts.Token));
        }

        Assert.True(await next);
        Assert.Equal("22E8BJ620700748", scan.Current.Serial);
        Assert.Equal(IPAddress.Loopback, scan.Current.Address);
    }

    [Fact]
    public void A_found_printer_suggests_its_address_and_serial_number()
    {
        var printer = BambuLabConnector.Describe(Parse(X1, "192.168.1.109"));

        Assert.Equal(BambuLabConnector.Id, printer.ConnectorId);
        Assert.Equal("х1", printer.Name);
        Assert.Equal("192.168.1.109", printer.Address);
        Assert.Equal("BL-P001", printer.Model);
        Assert.Equal("192.168.1.109", printer.SuggestedSettings["url"]);
        Assert.Equal("00M09D530300548", printer.SuggestedSettings["serialNumber"]);
        Assert.False(printer.SuggestedSettings.ContainsKey("apiKey"));
    }

    [Theory]
    [InlineData("192.168.1.102", null, "192.168.1.102")]
    [InlineData("192.168.1.102", "192.168.1.140", "192.168.1.140")]
    [InlineData("192.168.1.140", "192.168.1.140", "192.168.1.102")]
    [InlineData("192.168.1.140", "192.168.1.150", "192.168.1.102")]
    public void After_a_failed_attempt_the_session_alternates_between_the_saved_and_the_announced_address(
        string failed, string? announced, string expected)
    {
        Assert.Equal(expected, MqttClient.NextHost(failed, "192.168.1.102", announced));
    }

    [Theory]
    [InlineData(20, true, 5)]
    [InlineData(20, false, 20)]
    public void An_announced_address_is_tried_without_waiting_out_the_backoff(int backoff, bool tryingAnnounced, int expected)
    {
        Assert.Equal(TimeSpan.FromSeconds(expected), MqttClient.RetryWait(TimeSpan.FromSeconds(backoff), tryingAnnounced));
    }

    [Theory]
    [InlineData(8883, "192.168.1.109")]
    [InlineData(9000, "192.168.1.109:9000")]
    public void A_session_at_an_announced_address_suggests_it_with_a_custom_port_kept(int port, string expected)
    {
        var condition = MqttClient.AddressChange("192.168.1.109", port, "192.168.1.101");

        Assert.Equal(expected, condition.SuggestedAddress);
        Assert.Equal(OctaGrid.Extensions.Models.PrinterSeverity.Info, condition.Severity);
    }

    [Theory]
    [InlineData(OctaGrid.Extensions.Models.UniversalPrinterState.Idle, 1)]
    [InlineData(OctaGrid.Extensions.Models.UniversalPrinterState.Offline, 0)]
    public void An_offline_report_does_not_suggest_an_address(OctaGrid.Extensions.Models.UniversalPrinterState state, int expected)
    {
        var report = new OctaGrid.Extensions.Models.PrinterTelemetry(Guid.NewGuid()) { State = state };

        var sent = MqttClient.WithAddressChange(report, MqttClient.AddressChange("192.168.1.109", 8883, "192.168.1.101"));

        Assert.Equal(expected, sent.Conditions.Count);
    }

    [Fact]
    public void A_host_at_an_announced_address_is_the_printer_only_if_its_certificate_names_the_serial()
    {
        using var printer = Certificate("22E8BJ620700748");
        using var other = Certificate("0948DB5C0700060");

        Assert.True(BambuIdentity.IsPrinter(printer, "22E8BJ620700748"));
        Assert.False(BambuIdentity.IsPrinter(other, "22E8BJ620700748"));
        Assert.False(BambuIdentity.IsPrinter(null, "22E8BJ620700748"));
    }

    [Fact]
    public void An_outage_reads_the_same_on_every_attempt_while_the_session_alternates_between_addresses()
    {
        const string timedOut = "Timed out connecting to 192.168.1.102:8883.";
        var atSaved = MqttClient.Outage(timedOut, atAnnouncedAddress: false, reported: null, tryingNext: "192.168.1.140");
        var atAnnounced = MqttClient.Outage("The device at 192.168.1.140 did not prove it is this printer.", atAnnouncedAddress: true, reported: atSaved, tryingNext: null);
        var atSavedAgain = MqttClient.Outage(timedOut, atAnnouncedAddress: false, reported: atAnnounced, tryingNext: "192.168.1.140");

        Assert.Equal("Timed out connecting to 192.168.1.102:8883. The printer announced itself at 192.168.1.140; trying that address too.", atSaved);
        Assert.Equal(atSaved, atAnnounced);
        Assert.Equal(atSaved, atSavedAgain);
        Assert.Equal(timedOut, MqttClient.Outage(timedOut, atAnnouncedAddress: false, reported: null, tryingNext: null));
    }

    [Theory]
    [InlineData(-5_000.0)]
    [InlineData(-1.0)]
    [InlineData(double.MaxValue)]
    public async Task A_scan_with_a_negative_or_endless_timeout_runs_a_bounded_time(double milliseconds)
    {
        var time = new TimerTime();
        var discovery = new BambuDiscovery(time: time, port: FreeUdpPort());
        discovery.Observe(Parse(H2d, "192.168.1.115"));
        var timeout = milliseconds == double.MaxValue ? TimeSpan.MaxValue : TimeSpan.FromMilliseconds(milliseconds);

        var scan = discovery.ScanAsync(timeout, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken).AsTask();
        if (timeout > TimeSpan.Zero)
        {
            await time.TimerCreated.WaitAsync(TestContext.Current.CancellationToken);
            time.Advance(BambuDiscovery.MaxScanTime);
        }

        var found = await scan;
        Assert.Equal("0948DB5C0700060", Assert.Single(found).Serial);
    }

    [Fact]
    public async Task A_port_that_is_taken_is_tried_again_until_it_is_free()
    {
        var port = FreeUdpPort();
        var time = new TimerTime();
        var discovery = new BambuDiscovery(time: time, port: port);
        var blocker = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = true };
        blocker.Client.Bind(new IPEndPoint(IPAddress.Any, port));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        using var lease = discovery.Listen();
        await time.TimerCreated.WaitAsync(cts.Token);
        blocker.Dispose();
        time.Advance(TimeSpan.FromSeconds(5));

        await using var scan = discovery.ScanAsync(TimeSpan.FromMinutes(5), cts.Token).GetAsyncEnumerator(cts.Token);
        var next = scan.MoveNextAsync().AsTask();
        using var printer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var datagram = Datagram(P2s.Replace("192.168.1.102", "127.0.0.1", StringComparison.Ordinal));
        while (!next.IsCompleted)
        {
            await printer.SendAsync(datagram, new IPEndPoint(IPAddress.Loopback, port), cts.Token);
            await Task.WhenAny(next, Task.Delay(50, cts.Token));
        }

        Assert.True(await next);
        Assert.Equal("22E8BJ620700748", scan.Current.Serial);
    }

    private static X509Certificate2 Certificate(string commonName)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={commonName}, O=BBL Technologies Co. Ltd, C=CN", key, HashAlgorithmName.SHA256);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    private static int FreeUdpPort()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    /// <summary>A clock whose timers fire only when the test moves it on.</summary>
    private sealed class TimerTime : TimeProvider
    {
        private readonly List<Timer> _timers = [];
        private readonly TaskCompletionSource _timerCreated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private DateTimeOffset _now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

        public Task TimerCreated => _timerCreated.Task;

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
            _timerCreated.TrySetResult();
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

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
