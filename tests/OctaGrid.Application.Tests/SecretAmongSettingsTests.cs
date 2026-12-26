using Microsoft.EntityFrameworkCore;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Tests;

/// <summary>
/// Settings are saved as plain text and shown to everyone who may view the printer, so a value the connector declares as
/// a secret is refused among them, whoever sends it.
/// </summary>
public sealed class SecretAmongSettingsTests : IDisposable
{
    private const string Connector = "octagrid.moonraker";
    private const string Url = "http://192.168.1.5";
    private const string ApiKey = "typed-key-value";

    private readonly AgentLinkFixture _fixture = new();

    public SecretAmongSettingsTests()
    {
        _fixture.ForgetConnectors();
        _fixture.Link.Connectors.Add(new ConnectorDescriptor(
            Connector, "Moonraker", "1.0.0", "Acme", ConnectorCapabilities.None,
            [new SettingField("url", "Address"), new SettingField("apiKey", "API key", Required: false, Secret: true)]));
    }

    private static CancellationToken None => CancellationToken.None;

    public void Dispose() => _fixture.Dispose();

    private static Dictionary<string, string> Settings(string? apiKey = null) =>
        apiKey is null ? new() { ["url"] = Url } : new() { ["url"] = Url, ["apiKey"] = apiKey };

    private Guid User(Role role) => role == Role.Owner ? _fixture.UserId : _fixture.AddMember(role);

    private async Task<PrinterResponse> Create(Guid userId, Dictionary<string, string> settings, string connector = Connector)
    {
        await using var context = _fixture.NewContext();
        return await _fixture.Printers(context).Create(
            userId, _fixture.WorkspaceId, new CreatePrinterRequest("Printer", connector, settings, new Dictionary<string, string>()), None);
    }

    private async Task Update(Guid userId, Guid printerId, Dictionary<string, string> settings)
    {
        await using var context = _fixture.NewContext();
        await _fixture.Printers(context).Update(
            userId, printerId, new UpdatePrinterRequest("Renamed", Connector, settings, null, Stored(printerId).Version), None);
    }

    private Printer Stored(Guid printerId)
    {
        using var context = _fixture.NewContext();
        return context.Printers.AsNoTracking().Single(p => p.Id == printerId);
    }

    private static void AssertRefused(ValidationException error)
    {
        var text = error + string.Concat(error.Failures.Values.SelectMany(m => m));
        Assert.Contains("'apiKey'", text);
        Assert.DoesNotContain(ApiKey, text);
    }

    [Theory]
    [InlineData(Role.Admin)]
    [InlineData(Role.Owner)]
    public async Task A_new_printer_is_refused(Role role)
    {
        AssertRefused(await Assert.ThrowsAsync<ValidationException>(() => Create(User(role), Settings(ApiKey))));

        await using var context = _fixture.NewContext();
        Assert.Empty(context.Printers);
    }

    [Theory]
    [InlineData(Role.Admin)]
    [InlineData(Role.Owner)]
    public async Task A_change_is_refused_and_nothing_is_saved(Role role)
    {
        var userId = User(role);
        var printer = await Create(userId, Settings());

        AssertRefused(await Assert.ThrowsAsync<ValidationException>(() => Update(userId, printer.Id, Settings(ApiKey))));

        Assert.Equal("Printer", Stored(printer.Id).Name);
        Assert.Equal(Settings(), Stored(printer.Id).Settings);
    }

    [Fact]
    public async Task It_is_still_refused_while_the_agent_is_offline_when_its_connectors_are_known()
    {
        var printer = await Create(_fixture.UserId, Settings());
        _fixture.Link.Unreachable.Add(_fixture.AgentId);

        AssertRefused(await Assert.ThrowsAsync<ValidationException>(() => Update(_fixture.UserId, printer.Id, Settings(ApiKey))));
    }

    [Fact]
    public async Task An_empty_value_is_no_secret()
    {
        var printer = await Create(_fixture.UserId, Settings(apiKey: " "));

        Assert.Equal("Printer", Stored(printer.Id).Name);
    }

    [Fact]
    public async Task Printers_can_be_saved_when_the_connector_cannot_be_looked_up()
    {
        await Create(_fixture.UserId, Settings(), "acme.missing");
        var printer = await Create(_fixture.UserId, Settings());
        _fixture.UnassignPrinter(printer.Id);
        await Update(_fixture.UserId, printer.Id, Settings());
        Assert.Equal("Renamed", Stored(printer.Id).Name);

        // An agent that was never reached since the backend started.
        using var other = new AgentLinkFixture();
        other.ForgetConnectors();
        other.Link.Unreachable.Add(other.AgentId);
        await other.CreatePrinter();
        Assert.DoesNotContain(other.Link.Sent, s => s.Request is GetConnectorsRequest);
    }
}
