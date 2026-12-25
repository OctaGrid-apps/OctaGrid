using System.Net;
using System.Net.Sockets;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Tests;

/// <summary>The one-shot check of the entered settings, against the real MQTT client and a printer on loopback.</summary>
public sealed class BambuConnectionTestTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("og-bambu-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string StoredFile => Path.Combine(_folder, BambuCertificates.FileName);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task Correct_settings_succeed_and_the_connection_is_closed()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());

        var result = await TestAsync(printer.Address);

        Assert.Equal(ConnectionTestResult.Ok(), result);
        Assert.Equal((1, 1), (printer.Handshakes, printer.Logins));
        await printer.Disconnected.WaitAsync(TimeSpan.FromSeconds(30), Ct);
    }

    [Theory]
    [InlineData(null, "device/+/report")]
    [InlineData("01P00A000000001", "device/01P00A000000001/report")]
    public async Task The_reports_a_session_would_ask_for_are_asked_for(string? serial, string topic)
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate(serial ?? FakeBambuPrinter.Serial));

        await TestAsync(printer.Address, serial: serial);

        Assert.Equal(topic, printer.Topic);
    }

    [Fact]
    public async Task A_printer_with_another_serial_number_never_gets_the_access_code()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());

        var result = await TestAsync(printer.Address, serial: "01P00A000000001");

        Assert.False(result.Success);
        Assert.Contains("serial number", result.Error);
        Assert.Equal(0, printer.Logins);
    }

    [Fact]
    public async Task A_refused_access_code_is_named_as_the_reason()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate()) { RefusesLogin = true };

        var result = await TestAsync(printer.Address);

        Assert.False(result.Success);
        Assert.Contains("access code", result.Error);
    }

    [Fact]
    public async Task A_refused_subscription_fails()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate()) { RefusesSubscription = true };

        var result = await TestAsync(printer.Address);

        Assert.False(result.Success);
        Assert.Contains("refused the subscription", result.Error);
    }

    [Fact]
    public async Task A_printer_that_stops_answering_after_the_login_fails_with_that_reason()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate()) { IgnoresSubscription = true };
        var clock = new TimeoutClock(only: TimeSpan.FromSeconds(10));

        var test = TestAsync(printer.Address, time: clock);
        await clock.TimeOutUntilAsync(test).WaitAsync(TimeSpan.FromSeconds(20), Ct);

        var result = await test;
        Assert.False(result.Success);
        Assert.Equal("Connected, but the printer did not answer in time.", result.Error);
        Assert.Equal(1, printer.Logins);
    }

    [Theory]
    [InlineData("", FakeBambuPrinter.AccessCode, "not a valid printer address")]
    [InlineData("127.0.0.1", null, "access code is not set")]
    public async Task Settings_that_cannot_work_fail_with_the_reason(string address, string? accessCode, string reason)
    {
        var result = await TestAsync(address, accessCode);

        Assert.False(result.Success);
        Assert.Contains(reason, result.Error);
    }

    [Fact]
    public async Task An_address_where_nothing_answers_fails_with_a_reason()
    {
        // Bound but not listening, so connections are refused and nothing else can take the port.
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        var result = await TestAsync(reserved.LocalEndPoint!.ToString()!);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Fact]
    public async Task Cancelling_ends_the_test_without_a_verdict()
    {
        // Accepts the connection but never answers the handshake.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var test = TestAsync(listener.LocalEndpoint.ToString()!, cancellationToken: cts.Token);
            using var connection = await listener.AcceptTcpClientAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Ct);

            await cts.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => test);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task A_saved_printer_with_another_certificate_never_gets_the_access_code()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());
        Remember(BambuCertificates.KeyOf(printer.Certificate)!);
        Assert.True((await TestAsync(printer.Address)).Success);
        printer.Certificate = FakeBambuPrinter.CreateCertificate();

        var result = await TestAsync(printer.Address);

        Assert.False(result.Success);
        Assert.Contains("different certificate", result.Error);
        Assert.Contains("save the settings", result.Error);
        Assert.Equal(1, printer.Logins);
    }

    [Fact]
    public async Task A_remembered_certificate_that_cannot_be_read_blocks_the_test()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());
        await File.WriteAllTextAsync(StoredFile, "not json", Ct);

        var result = await TestAsync(printer.Address);

        Assert.False(result.Success);
        Assert.Contains("cannot read", result.Error);
        Assert.Contains("save the settings", result.Error);
        Assert.Equal(0, printer.Logins);
    }

    [Fact]
    public async Task A_test_remembers_no_certificate_so_the_next_printer_can_be_tested()
    {
        await using var first = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());
        await using var second = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate());

        Assert.True((await TestAsync(first.Address)).Success);
        Assert.True((await TestAsync(second.Address)).Success);

        Assert.False(File.Exists(StoredFile));
    }

    private void Remember(string key) => File.WriteAllText(StoredFile, $$"""{"Mqtt":"{{key}}","Ftps":null}""");

    private async Task<ConnectionTestResult> TestAsync(
        string address, string? accessCode = FakeBambuPrinter.AccessCode, string? serial = null, CancellationToken? cancellationToken = null, TimeProvider? time = null)
    {
        var settings = new Dictionary<string, string> { ["url"] = address };
        if (accessCode is not null)
        {
            settings["apiKey"] = accessCode;
        }

        if (serial is not null)
        {
            settings["serialNumber"] = serial;
        }

        await using var client = new MqttClient(
            new PrinterProfile(Guid.NewGuid(), BambuLabConnector.Id, settings), certificates: new BambuCertificates(() => _folder), time: time);
        return await client.TestConnectionAsync(cancellationToken ?? Ct);
    }
}
