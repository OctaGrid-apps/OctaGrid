using System.Security.Cryptography;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Testing;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// The access code goes only to the certificate a printer was known by before, over MQTT and FTPS, until the user trusts
/// another one.
/// </summary>
public sealed class BambuCertificateTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("og-bambu-").FullName;

    private string StoredFile => Path.Combine(_folder, BambuCertificates.FileName);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task The_same_certificate_is_accepted_after_a_restart()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());

        await ConnectOnceAsync(printer);
        await ConnectOnceAsync(printer);

        Assert.Equal(2, printer.Logins);
    }

    [Theory]
    [InlineData("Bambu Lab A1", true)]
    [InlineData("Bambu Lab A2L", false)]
    public async Task A_connected_printer_has_a_camera_only_when_its_model_has_one_that_can_be_shown(string model, bool expected)
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate()) { ProductName = model };
        await using var session = new Session(printer, Store());
        await session.UntilAsync(t => t.State == UniversalPrinterState.Idle);

        Assert.Equal(expected, await session.Client.GetCameraAsync(TestContext.Current.CancellationToken) is not null);
        if (!expected)
        {
            await Assert.ThrowsAsync<CameraUnavailableException>(() => WatchAsync(session));
        }
    }

    [Fact]
    public async Task A_printer_that_has_not_said_what_it_does_is_asked_again()
    {
        var time = new ManualTimeProvider();
        var waiting = time.NextTimerCreated();
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate()) { LosesFirstFullState = true };
        await using var session = new Session(printer, Store(), time);

        Assert.Equal(UniversalPrinterState.Connecting, (await session.UntilAsync(_ => true)).State);
        await waiting.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(UniversalPrinterState.Printing, (await session.UntilAsync(t => t.State != UniversalPrinterState.Connecting)).State);
    }

    [Fact]
    public async Task A_video_camera_whose_live_view_is_off_is_offered_and_says_so()
    {
        Assert.SkipUnless(BambuVideoCamera.IsSupported, "This system cannot decode video.");
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate()) { ProductName = "Bambu Lab H2D" };
        await using var session = new Session(printer, Store());
        await session.UntilAsync(t => t.State == UniversalPrinterState.Idle);

        Assert.NotNull(await session.Client.GetCameraAsync(TestContext.Current.CancellationToken));
        var error = await Assert.ThrowsAsync<CameraUnavailableException>(() => WatchAsync(session));

        Assert.Equal("LAN live view is off. Turn it on in the printer's settings.", error.Message);
    }

    private static async Task WatchAsync(Session session)
    {
        await foreach (var _ in session.Client.StreamCameraAsync(TestContext.Current.CancellationToken))
        {
        }
    }

    [Fact]
    public async Task A_renewed_certificate_with_the_same_key_is_accepted()
    {
        using var key = RSA.Create(2048);
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate(key: key));
        await ConnectOnceAsync(printer);

        printer.Certificate = FakeBambuPrinter.CreateCertificate(key: key);
        await ConnectOnceAsync(printer);

        Assert.Equal(2, printer.Logins);
    }

    [Fact]
    public async Task A_changed_certificate_never_gets_the_access_code_and_is_reported()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());
        await ConnectOnceAsync(printer);
        printer.Certificate = FakeBambuPrinter.CreateCertificate();

        await using var session = new Session(printer, Store());
        var report = await session.UntilAsync(IsBlocked);

        Assert.Equal(1, printer.Logins);
        Assert.Equal(UniversalPrinterState.Offline, report.State);
        var condition = Assert.Single(report.Conditions);
        Assert.Equal(PrinterSeverity.Error, condition.Severity);
        Assert.Equal(BambuCertificates.KeyOf(printer.Certificate), condition.IdentityToTrust);
        Assert.True(condition.Message.Length <= 256);
    }

    [Fact]
    public async Task Trusting_the_new_certificate_connects_at_once_and_is_remembered()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());
        await ConnectOnceAsync(printer);
        var old = printer.Certificate;
        printer.Certificate = FakeBambuPrinter.CreateCertificate();

        await using (var session = new Session(printer, Store()))
        {
            var blocked = await session.UntilAsync(IsBlocked);
            await session.Client.TrustIdentityAsync(blocked.Conditions[0].IdentityToTrust!, TestContext.Current.CancellationToken);
            var connected = await session.UntilAsync(t => t.State == UniversalPrinterState.Idle);
            Assert.Empty(connected.Conditions);
        }

        await ConnectOnceAsync(printer);
        Assert.Equal(3, printer.Logins);

        printer.Certificate = old;
        await using var later = new Session(printer, Store());
        await later.UntilAsync(IsBlocked);
        Assert.Equal(3, printer.Logins);
    }

    [Fact]
    public async Task Only_the_certificate_that_waits_can_be_trusted()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());
        await ConnectOnceAsync(printer);
        printer.Certificate = FakeBambuPrinter.CreateCertificate();
        using var other = FakeBambuPrinter.CreateCertificate();
        await using var session = new Session(printer, Store());
        await session.UntilAsync(IsBlocked);

        await Assert.ThrowsAsync<ValidationException>(
            () => session.Client.TrustIdentityAsync(BambuCertificates.KeyOf(other)!, TestContext.Current.CancellationToken));

        Assert.Equal(1, printer.Logins);
    }

    [Fact]
    public async Task A_cancelled_approval_changes_nothing()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());
        await ConnectOnceAsync(printer);
        printer.Certificate = FakeBambuPrinter.CreateCertificate();
        await using (var session = new Session(printer, Store()))
        {
            var blocked = await session.UntilAsync(IsBlocked);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => session.Client.TrustIdentityAsync(blocked.Conditions[0].IdentityToTrust!, new CancellationToken(canceled: true)));
        }

        await using var later = new Session(printer, Store());
        await later.UntilAsync(IsBlocked);
        Assert.Equal(1, printer.Logins);
    }

    [Fact]
    public async Task A_device_that_refuses_the_access_code_is_not_remembered()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate()) { RefusesLogin = true };
        await using (var refused = new Session(printer, Store()))
        {
            await refused.UntilAsync(t => t.Conditions.Any(c => c.Code == "connection.failed"));
        }

        printer.RefusesLogin = false;
        printer.Certificate = FakeBambuPrinter.CreateCertificate();
        await ConnectOnceAsync(printer);

        Assert.Equal(2, printer.Logins);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"Mqtt":"short"}""")]
    [InlineData("not json")]
    public async Task An_unreadable_file_blocks_until_the_user_trusts_the_certificate(string content)
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());
        await File.WriteAllTextAsync(StoredFile, content, TestContext.Current.CancellationToken);

        await using (var session = new Session(printer, Store()))
        {
            var blocked = await session.UntilAsync(IsBlocked);
            Assert.Equal(0, printer.Logins);
            Assert.Contains("cannot read", blocked.Conditions[0].Message);
            await session.Client.TrustIdentityAsync(blocked.Conditions[0].IdentityToTrust!, TestContext.Current.CancellationToken);
            await session.UntilAsync(t => t.State == UniversalPrinterState.Idle);
        }

        await ConnectOnceAsync(printer);
        Assert.Equal(2, printer.Logins);
    }

    [Fact]
    public async Task A_file_that_becomes_readable_again_is_used()
    {
        Known("AA");
        var store = Store();
        using (new FileStream(StoredFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await store.LoadAsync(TestContext.Current.CancellationToken);
            Assert.False(store.AcceptConnection(Key("AA"), "host", announced: false, namesPrinter: true));
        }

        await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.True(store.AcceptConnection(Key("AA"), "host", announced: false, namesPrinter: true));
        Assert.Empty(store.Conditions);
    }

    [Fact]
    public async Task A_file_that_becomes_readable_again_corrects_the_reason_shown()
    {
        Known("AA");
        var store = Store();
        var reported = string.Empty;
        store.Changed += () => reported = store.Conditions[0].Message;
        using (new FileStream(StoredFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await store.LoadAsync(TestContext.Current.CancellationToken);
            store.AcceptConnection(Key("BB"), "host", announced: false, namesPrinter: true);
        }

        Assert.Contains("cannot read", reported);

        await store.LoadAsync(TestContext.Current.CancellationToken);
        store.AcceptConnection(Key("BB"), "host", announced: false, namesPrinter: true);

        Assert.Contains("different certificate", reported);
    }

    [Fact]
    public async Task A_decision_that_cannot_be_stored_does_not_hold()
    {
        Known("AA");
        var store = await LoadedAsync();
        Assert.False(store.AcceptConnection(Key("BB"), "host", announced: false, namesPrinter: true));
        Directory.CreateDirectory(StoredFile + ".tmp");

        await Assert.ThrowsAsync<StorageUnavailableException>(() => store.TrustAsync(Key("BB"), TestContext.Current.CancellationToken));

        Assert.False(store.AcceptConnection(Key("BB"), "host", announced: false, namesPrinter: true));
        Assert.Equal(Key("BB"), Assert.Single(store.Conditions).IdentityToTrust);
    }

    [Fact]
    public async Task The_host_that_names_the_printer_is_the_one_asked_about()
    {
        Known("AA");
        var store = await LoadedAsync();
        var changes = 0;
        store.Changed += () => changes++;

        for (var i = 0; i < 3; i++)
        {
            store.AcceptConnection(Key("BB"), "saved", announced: false, namesPrinter: false);
            store.AcceptConnection(Key("CC"), "announced", announced: true, namesPrinter: true);
        }

        Assert.Equal(Key("CC"), Assert.Single(store.Conditions).IdentityToTrust);
        Assert.Equal(2, changes);
        Assert.Equal("announced", await store.TrustAsync(Key("CC"), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Only_the_certificate_a_host_showed_last_can_be_trusted(bool announced, bool lastNamesPrinter)
    {
        Known("AA");
        var store = await LoadedAsync();
        store.AcceptConnection(Key("BB"), "host", announced, namesPrinter: true);
        store.AcceptConnection(Key("CC"), "host", announced, lastNamesPrinter);

        Assert.Equal(Key("CC"), Assert.Single(store.Conditions).IdentityToTrust);
        await Assert.ThrowsAsync<ValidationException>(() => store.TrustAsync(Key("BB"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Files_use_the_certificate_the_connection_is_known_by()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate(), files: true);
        Known(BambuCertificates.KeyOf(printer.Certificate)!);
        await using var pool = Files(printer, Store());

        await UseAsync(pool);

        Assert.Equal(1, printer.Logins);
    }

    [Fact]
    public async Task Files_never_send_the_access_code_before_the_connection_is_known()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate(), files: true);
        await using var pool = Files(printer, Store());

        await Assert.ThrowsAsync<StorageUnavailableException>(() => UseAsync(pool));

        Assert.Equal(0, printer.Logins);
        Assert.False(File.Exists(StoredFile));
    }

    [Fact]
    public async Task Files_with_another_certificate_are_refused_once_until_the_user_trusts_it()
    {
        Known("AA");
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate(), files: true);
        var store = Store();
        await using (var pool = Files(printer, store))
        {
            var refused = await Assert.ThrowsAsync<StorageUnavailableException>(() => UseAsync(pool));

            Assert.Contains("Trust new certificate", refused.Message);
            Assert.Equal((0, 1), (printer.Logins, printer.Handshakes));
            var condition = Assert.Single(store.Conditions);
            Assert.Equal(BambuCertificates.FilesConditionCode, condition.Code);
            Assert.True(condition.Message.Length <= 256);

            Assert.Null(await store.TrustAsync(condition.IdentityToTrust!, TestContext.Current.CancellationToken));
            await UseAsync(pool);
        }

        await using var afterRestart = Files(printer, Store());
        await UseAsync(afterRestart);
        Assert.Equal(2, printer.Logins);
        Assert.True((await LoadedAsync()).AcceptConnection(Key("AA"), "host", announced: false, namesPrinter: true));
    }

    [Fact]
    public async Task A_file_server_certificate_that_waits_is_reported_while_the_printer_is_connected()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());
        var store = Store();
        await using var session = new Session(printer, store);
        await session.UntilAsync(t => t.State == UniversalPrinterState.Idle);

        store.RefuseFiles(Key("BB"));
        var report = await session.UntilAsync(t => t.Conditions.Count > 0);

        Assert.Equal(UniversalPrinterState.Idle, report.State);
        var identity = Assert.Single(report.Conditions).IdentityToTrust;
        Assert.Equal(BambuCertificates.FilesIdentity(Key("BB")), identity);

        await session.Client.TrustIdentityAsync(identity!, TestContext.Current.CancellationToken);
        Assert.Equal(UniversalPrinterState.Idle, (await session.UntilAsync(t => t.Conditions.Count == 0)).State);
    }

    [Fact]
    public async Task Trusting_a_certificate_for_files_does_not_trust_it_for_the_connection()
    {
        Known("AA");
        var store = await LoadedAsync();
        store.RefuseFiles(Key("CC"));
        var shown = Assert.Single(store.Conditions).IdentityToTrust!;
        store.AcceptConnection(Key("CC"), "host", announced: false, namesPrinter: true);

        Assert.Null(await store.TrustAsync(shown, TestContext.Current.CancellationToken));

        Assert.Null(store.RefuseFiles(Key("CC")));
        Assert.False(store.AcceptConnection(Key("CC"), "host", announced: false, namesPrinter: true));
        Assert.Equal(BambuCertificates.ConditionCode, Assert.Single(store.Conditions).Code);
    }

    [Fact]
    public async Task A_stopped_session_stores_no_approval()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());
        await ConnectOnceAsync(printer);
        var stored = await File.ReadAllTextAsync(StoredFile, TestContext.Current.CancellationToken);
        printer.Certificate = FakeBambuPrinter.CreateCertificate();
        await using var session = new Session(printer, Store());
        var blocked = await session.UntilAsync(IsBlocked);
        await session.StopAsync();

        await Assert.ThrowsAsync<ValidationException>(
            () => session.Client.TrustIdentityAsync(blocked.Conditions[0].IdentityToTrust!, TestContext.Current.CancellationToken));

        Assert.Equal(stored, await File.ReadAllTextAsync(StoredFile, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Closing_waits_for_an_approval_that_is_being_stored()
    {
        Known("AA");
        using var saving = new ManualResetEventSlim();
        using var mayFinish = new ManualResetEventSlim();
        var loaded = false;
        var store = new BambuCertificates(() =>
        {
            if (loaded)
            {
                saving.Set();
                mayFinish.Wait(TimeSpan.FromSeconds(30));
            }

            return _folder;
        });
        await store.LoadAsync(TestContext.Current.CancellationToken);
        loaded = true;
        store.AcceptConnection(Key("BB"), "host", announced: false, namesPrinter: true);
        var approval = Task.Run(() => store.TrustAsync(Key("BB"), TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.True(saving.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        var closing = store.CloseAsync();
        Assert.False(closing.IsCompleted);

        mayFinish.Set();
        await closing;
        Assert.True((await LoadedAsync()).AcceptConnection(Key("BB"), "host", announced: false, namesPrinter: true));
        await approval;
    }

    [Fact]
    public async Task Reading_the_file_while_another_instance_stores_it_fails_neither()
    {
        Known("AA");
        var session = await LoadedAsync();
        var stored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unreadable = 0;
        var reading = Task.Run(async () =>
        {
            await stored.Task;
            for (var i = 0; i < 300; i++)
            {
                var test = await LoadedAsync();
                test.AcceptConnection(Key("CC"), "host", announced: false, namesPrinter: true);
                unreadable += test.Conditions[0].Message.Contains("cannot read", StringComparison.Ordinal) ? 1 : 0;
            }
        }, TestContext.Current.CancellationToken);

        try
        {
            for (var i = 0; !reading.IsCompleted; i++)
            {
                var key = Key(i % 2 == 0 ? "BB" : "AA");
                session.AcceptConnection(key, "host", announced: false, namesPrinter: true);
                await session.TrustAsync(key, TestContext.Current.CancellationToken);
                stored.TrySetResult();
            }
        }
        finally
        {
            stored.TrySetResult();
            await reading;
        }

        Assert.Equal(0, unreadable);
    }

    private static bool IsBlocked(PrinterTelemetry telemetry) =>
        telemetry.Conditions.Any(c => c.Code == BambuCertificates.ConditionCode);

    private static string Key(string start) => start.PadRight(SHA256.HashSizeInBytes * 2, '0');

    private void Known(string key) => File.WriteAllText(StoredFile, $$"""{"Mqtt":"{{Key(key)}}","Ftps":null}""");

    // A new one for each session, as after a restart.
    private BambuCertificates Store() => new(() => _folder);

    private async Task<BambuCertificates> LoadedAsync()
    {
        var store = Store();
        await store.LoadAsync(TestContext.Current.CancellationToken);
        return store;
    }

    private async Task ConnectOnceAsync(FakeBambuPrinter printer)
    {
        await using var session = new Session(printer, Store());
        await session.UntilAsync(t => t.State == UniversalPrinterState.Idle);
    }

    private static BambuFtpPool<FluentFTP.AsyncFtpClient> Files(FakeBambuPrinter printer, BambuCertificates store) =>
        BambuFtpPool.Create(() =>
        {
            var client = BambuFtps.CreateClient("127.0.0.1", FakeBambuPrinter.AccessCode, store, NullLogger.Instance);
            client.Port = printer.Port;
            return client;
        });

    private static Task<bool> UseAsync(BambuFtpPool<FluentFTP.AsyncFtpClient> pool) =>
        pool.RunAsync(client => Task.FromResult(client.IsAuthenticated), TestContext.Current.CancellationToken);

    private sealed class Session : ITelemetrySink, IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        private readonly Channel<PrinterTelemetry> _reports = Channel.CreateUnbounded<PrinterTelemetry>();
        private readonly Task _run;

        public Session(FakeBambuPrinter printer, BambuCertificates store, TimeProvider? time = null)
        {
            _cts.CancelAfter(TimeSpan.FromSeconds(30));
            var settings = new Dictionary<string, string> { ["url"] = printer.Address, ["apiKey"] = FakeBambuPrinter.AccessCode };
            Client = new MqttClient(new PrinterProfile(Guid.NewGuid(), BambuLabConnector.Id, settings), certificates: store, time: time);
            _run = Client.RunAsync(this, _cts.Token);
        }

        public MqttClient Client { get; }

        public void Send(PrinterTelemetry telemetry) => _reports.Writer.TryWrite(telemetry);

        public async Task<PrinterTelemetry> UntilAsync(Func<PrinterTelemetry, bool> matches)
        {
            while (true)
            {
                var report = await _reports.Reader.ReadAsync(_cts.Token);
                if (matches(report))
                {
                    return report;
                }
            }
        }

        public async Task StopAsync()
        {
            await _cts.CancelAsync();
            await _run;
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            await Client.DisposeAsync();
            _cts.Dispose();
        }
    }
}
