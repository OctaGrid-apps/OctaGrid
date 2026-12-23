using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Tests;

/// <summary>The built-in connectors are held to the same rules as any third-party connector.</summary>
public class ConnectorDescriptorTests
{
    private sealed class TestContext : IConnectorContext
    {
        public Microsoft.Extensions.Logging.ILogger Logger => NullLogger.Instance;

        public string DataDirectory => Path.GetTempPath();
    }

    private static IConnector Connector(string id) => id switch
    {
        MoonrakerConnector.Id => new MoonrakerConnector(),
        BambuLabConnector.Id => new BambuLabConnector(),
        _ => throw new ArgumentOutOfRangeException(nameof(id), id, null),
    };

    [Fact]
    public void Ids_are_stable()
    {
        Assert.Equal("octagrid.moonraker", MoonrakerConnector.Id);
        Assert.Equal("octagrid.bambu-mqtt", BambuLabConnector.Id);
    }

    [Theory]
    [InlineData(MoonrakerConnector.Id)]
    [InlineData(BambuLabConnector.Id)]
    public void Descriptor_is_well_formed(string id)
    {
        var connector = Connector(id);
        var descriptor = connector.Descriptor;

        Assert.True(ExtensionId.IsValid(descriptor.Id));
        Assert.Equal("OctaGrid", descriptor.Publisher);
        Assert.False(string.IsNullOrWhiteSpace(descriptor.DisplayName));
        Assert.False(string.IsNullOrWhiteSpace(descriptor.Version));
        Assert.Contains(descriptor.Settings, s => s.Key == "url" && s.Required);
        Assert.Equal(descriptor.Settings.Count, descriptor.Settings.Select(s => s.Key).Distinct().Count());
        Assert.All(descriptor.Settings, s => Assert.False(string.IsNullOrWhiteSpace(s.Label)));
    }

    [Theory]
    [InlineData(MoonrakerConnector.Id)]
    [InlineData(BambuLabConnector.Id)]
    public async Task Declared_capabilities_match_what_the_session_implements(string id)
    {
        var connector = Connector(id);
        var profile = new PrinterProfile(
            Guid.NewGuid(), connector.Descriptor.Id, new Dictionary<string, string> { ["url"] = "127.0.0.1" });

        await using var session = connector.CreateSession(profile, new TestContext());

        Assert.Null(CapabilityInspector.FindMismatch(connector, session));
    }

    [Fact]
    public void The_api_key_is_a_secret_and_the_bambu_access_code_is_required()
    {
        var accessCode = new BambuLabConnector().Descriptor.Settings.Single(s => s.Key == "apiKey");
        var apiKey = new MoonrakerConnector().Descriptor.Settings.Single(s => s.Key == "apiKey");

        Assert.True(accessCode.Secret);
        Assert.True(accessCode.Required);
        Assert.True(apiKey.Secret);
        Assert.False(apiKey.Required);
    }

    [Fact]
    public void Only_moonraker_sends_its_secret_unencrypted_for_some_addresses()
    {
        var moonraker = new MoonrakerConnector().Descriptor.Settings.Single(s => s.Key == "url");

        Assert.Equal(["https", "wss"], moonraker.EncryptedSchemes);
        Assert.All(new BambuLabConnector().Descriptor.Settings, s => Assert.Null(s.EncryptedSchemes));
    }

    [Theory]
    [InlineData("192.168.1.20:7125")]
    [InlineData("http://printer.local")]
    [InlineData("ws://printer.local")]
    [InlineData("https://printer.local")]
    [InlineData("WSS://printer.local")]
    public void The_schemes_moonraker_declares_as_encrypted_are_the_ones_it_reaches_over_tls(string address)
    {
        var schemes = new MoonrakerConnector().Descriptor.Settings.Single(s => s.Key == "url").EncryptedSchemes!;
        Assert.True(MoonrakerAddress.TryParse(address, out var parsed));

        var declared = schemes.Any(s => address.StartsWith($"{s}://", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(parsed.Http.Scheme == "https" && parsed.WebSocket.Scheme == "wss", declared);
    }

    [Fact]
    public void Bambu_serial_number_is_optional() =>
        Assert.False(new BambuLabConnector().Descriptor.Settings.Single(s => s.Key == "serialNumber").Required);
}
