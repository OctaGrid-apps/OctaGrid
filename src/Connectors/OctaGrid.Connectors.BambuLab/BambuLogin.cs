using MQTTnet;
using MQTTnet.Exceptions;
using MQTTnet.Formatter;
using MQTTnet.Protocol;
using AppException = OctaGrid.Extensions.Models.Exceptions.AppException;
using AuthenticationException = System.Security.Authentication.AuthenticationException;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// One attempt to sign in to a printer's MQTT broker, the same for a session and for a connection test. The access code
/// is sent only after the host's certificate was accepted.
/// </summary>
internal static class BambuLogin
{
    public const string NoAccessCodeMessage = "The printer's LAN access code is not set.";

    private const string Username = "bblp";

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(20);

    private static readonly MqttClientFactory Factory = new();

    public static string InvalidAddressMessage(string address) => $"'{address}' is not a valid printer address.";

    /// <summary>
    /// Connects <paramref name="client"/> and signs in. The certificate is only checked against what is remembered;
    /// remembering a first one is left to the caller.
    /// </summary>
    /// <param name="serial">The printer's serial number, or null when it is not known.</param>
    /// <param name="announced">
    /// The host is where the printer announced itself, not its saved address, so it must prove that it is the printer
    /// before the access code goes to it.
    /// </param>
    /// <param name="requireSerial">
    /// The host must prove that it is the printer even at the saved address. Needs <paramref name="serial"/>.
    /// </param>
    /// <returns>The key of the certificate the host showed.</returns>
    public static async Task<string> ConnectAsync(
        IMqttClient client,
        BambuCertificates certificates,
        string host,
        int port,
        string accessCode,
        string? serial,
        bool announced,
        bool requireSerial,
        CancellationToken cancellationToken)
    {
        var notThePrinter = false;
        var untrusted = false;
        string? key = null;
        var options = new MqttClientOptionsBuilder()
            .WithTcpServer(host, port)
            .WithCredentials(Username, accessCode)
            // Random per connection: two OctaGrid instances watching one printer must not share an id,
            // because the broker would then kick each of them off in turn, forever.
            .WithClientId($"octagrid-{Guid.NewGuid():N}"[..21])
            .WithProtocolVersion(MqttProtocolVersion.V311)
            .WithCleanSession()
            .WithKeepAlivePeriod(KeepAlive)
            .WithTimeout(ConnectTimeout)
            .WithTlsOptions(tls => tls
                .UseTls()
                // The printer presents a certificate of Bambu's own CA, so the chain can't be validated
                // against the system store. The key it showed first is required instead; only the first
                // connection is not protected against MITM. MQTTnet sends the access code after this.
                .WithCertificateValidationHandler(args =>
                {
                    var namesPrinter = serial is not null && BambuIdentity.IsPrinter(args.Certificate, serial);
                    notThePrinter = (announced || requireSerial) && !namesPrinter;
                    if (notThePrinter)
                    {
                        return false;
                    }

                    key = BambuCertificates.KeyOf(args.Certificate);
                    untrusted = !certificates.AcceptConnection(key, host, announced, namesPrinter);
                    return !untrusted;
                }))
            .Build();

        await certificates.LoadAsync(cancellationToken).ConfigureAwait(false);
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectCts.CancelAfter(ConnectTimeout);
        MqttClientConnectResult connected;
        try
        {
            connected = await client.ConnectAsync(options, connectCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (notThePrinter)
        {
            throw new NotThePrinterException(ex);
        }
        catch (Exception ex) when (untrusted)
        {
            throw new UntrustedCertificateException(ex);
        }

        // MQTTnet's own exception doesn't expose the broker's reason, so a refused login is
        // checked here, where it can be told apart from a network failure.
        if (connected.ResultCode != MqttClientConnectResultCode.Success)
        {
            throw new BrokerRefusedException(connected.ResultCode);
        }

        return key!;
    }

    /// <summary>
    /// Asks for the printer's reports: its exact topic once the serial is known, otherwise the wildcard, which on the
    /// printer's own LAN broker only ever matches this one printer and lets a session learn the serial.
    /// </summary>
    /// <returns>The topic.</returns>
    public static async Task<string> SubscribeAsync(IMqttClient client, string? serial, CancellationToken cancellationToken)
    {
        var topic = BambuTopics.Report(serial ?? "+");
        var options = Factory.CreateSubscribeOptionsBuilder()
            .WithTopicFilter(topic, MqttQualityOfServiceLevel.AtMostOnce)
            .Build();

        var subscribed = await client.SubscribeAsync(options, cancellationToken).ConfigureAwait(false);
        return subscribed.Items.Any(i => (int)i.ResultCode >= 0x80)
            ? throw new InvalidOperationException($"The printer refused the subscription to '{topic}'.")
            : topic;
    }

    public static async Task DisconnectQuietlyAsync(IMqttClient client)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().Build(), cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Best effort only.
        }
    }

    /// <summary>Why an attempt failed, for the user.</summary>
    public static string Describe(Exception ex, string host, int port) => ex switch
    {
        BrokerRefusedException
        {
            ResultCode: MqttClientConnectResultCode.BadUserNameOrPassword or MqttClientConnectResultCode.NotAuthorized
        } => "Authentication failed — check the printer's LAN access code.",
        BrokerRefusedException refused => $"The printer refused the connection ({refused.ResultCode}).",
        OperationCanceledException or MqttCommunicationTimedOutException => $"Timed out connecting to {host}:{port}.",
        AppException refused => refused.Message,
        UntrustedCertificateException => "The printer's certificate is not trusted.",
        NotThePrinterException => $"The device at {host} did not prove it is this printer: its certificate does not name the printer's serial number.",
        AuthenticationException => "The TLS handshake with the printer failed.",
        _ => (ex.InnerException ?? ex).Message
    };

    private sealed class NotThePrinterException : Exception
    {
        public NotThePrinterException(Exception inner)
            : base("The host's certificate does not name the printer's serial number.", inner)
        {
        }
    }

    private sealed class UntrustedCertificateException : Exception
    {
        public UntrustedCertificateException(Exception inner)
            : base("The host's certificate is not the one remembered for the printer.", inner)
        {
        }
    }

    private sealed class BrokerRefusedException : Exception
    {
        public BrokerRefusedException(MqttClientConnectResultCode resultCode)
        {
            ResultCode = resultCode;
        }

        public MqttClientConnectResultCode ResultCode { get; }
    }
}
