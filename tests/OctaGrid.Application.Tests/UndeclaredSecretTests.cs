using Microsoft.EntityFrameworkCore;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Tests;

/// <summary>
/// A secret wins over a setting with the same key and only its name is shown, so a user who may not read secrets
/// (<see cref="Role.Admin"/>) could hide an address among them, and a key entered later by an <see cref="Role.Owner"/>
/// would go there. Such a user saves only the secrets the connector declares.
/// </summary>
public sealed class UndeclaredSecretTests : IDisposable
{
    private const string Connector = "octagrid.moonraker";
    private const string OtherConnector = "acme.other";
    private const string RealUrl = "http://192.168.1.5";
    private const string HiddenUrl = "http://10.0.0.66";
    private const string ApiKey = "typed-key-value";

    private readonly AgentLinkFixture _fixture = new();
    private readonly Guid _adminId;

    public UndeclaredSecretTests()
    {
        _adminId = _fixture.AddMember(Role.Admin);
        _fixture.Link.Connectors.Add(Describe(
            Connector, new SettingField("url", "Address"), new SettingField("proxy", "Proxy", Required: false), new SettingField("apiKey", "API key", Required: false, Secret: true)));
        _fixture.Link.Connectors.Add(Describe(OtherConnector, new SettingField("url", "Address"), new SettingField("token", "Token", Required: false, Secret: true)));
    }

    private static CancellationToken None => CancellationToken.None;

    public void Dispose() => _fixture.Dispose();

    private static ConnectorDescriptor Describe(string id, params SettingField[] fields) =>
        new(id, "Printer software", "1.0.0", "Acme", ConnectorCapabilities.None, fields);

    private static Dictionary<string, string> Values(params (string Key, string Value)[] values) =>
        values.ToDictionary(v => v.Key, v => v.Value);

    private static Dictionary<string, string> Url() => Values(("url", RealUrl));

    private async Task<PrinterResponse> Create(
        Guid userId, Dictionary<string, string> secrets, string connector = Connector, Guid? agentId = null)
    {
        await using var context = _fixture.NewContext();
        return await _fixture.Printers(context).Create(
            userId, _fixture.WorkspaceId, new CreatePrinterRequest("Printer", connector, Url(), secrets, AgentId: agentId), None);
    }

    private async Task Update(Guid userId, Guid printerId, Dictionary<string, string>? secrets, string connector = Connector)
    {
        await using var context = _fixture.NewContext();
        var version = (await context.Printers.AsNoTracking().SingleAsync(p => p.Id == printerId, None)).Version;
        await _fixture.Printers(context).Update(userId, printerId, new UpdatePrinterRequest("Renamed", connector, Url(), secrets, version), None);
    }

    private async Task<IReadOnlyList<PrinterResponse>> Import(Guid userId, Dictionary<string, string>? secrets)
    {
        await using var context = _fixture.NewContext();
        var entry = new PrinterProfileEntry("Imported", Connector, Url(), secrets);
        return await _fixture.ProfileFiles(context).Import(userId, _fixture.WorkspaceId, new ImportPrinterProfilesRequest([entry]), None);
    }

    private IReadOnlyDictionary<string, string> Saved(Guid printerId)
    {
        using var context = _fixture.NewContext();
        return _fixture.Secrets(context).Read(printerId, context.Printers.AsNoTracking().Single(p => p.Id == printerId).ProtectedSecrets).Values;
    }

    private (string Name, string ConnectorId, string? Secrets, long Version) Stored(Guid printerId)
    {
        using var context = _fixture.NewContext();
        var printer = context.Printers.AsNoTracking().Single(p => p.Id == printerId);
        return (printer.Name, printer.ConnectorId, printer.ProtectedSecrets, printer.Version);
    }

    private int PrinterCount()
    {
        using var context = _fixture.NewContext();
        return context.Printers.Count();
    }

    private void RemoveAgent()
    {
        using var context = _fixture.NewContext();
        context.Agents.Remove(context.Agents.Single(a => a.Id == _fixture.AgentId));
        context.SaveChanges();
    }

    private static void AssertRefused(ValidationException error, string expected)
    {
        var text = error + string.Concat(error.Failures.Values.SelectMany(m => m));
        Assert.Contains(expected, text);
        Assert.DoesNotContain(HiddenUrl, text);
        Assert.DoesNotContain(ApiKey, text);
    }

    [Theory]
    [InlineData("url")]
    [InlineData("proxy")]
    [InlineData("undeclared")]
    [InlineData("APIKEY")]
    public async Task An_admin_cannot_create_a_printer_with_a_secret_the_connector_does_not_declare(string key)
    {
        AssertRefused(
            await Assert.ThrowsAsync<ValidationException>(() => Create(_adminId, Values(("apiKey", ApiKey), (key, HiddenUrl)))),
            $"has no secret '{key}'");

        Assert.Equal(0, PrinterCount());
    }

    [Theory]
    [InlineData("url")]
    [InlineData("proxy")]
    public async Task An_admin_cannot_add_such_a_secret_to_a_printer(string key)
    {
        var printer = await Create(_adminId, []);
        var before = Stored(printer.Id);

        AssertRefused(
            await Assert.ThrowsAsync<ValidationException>(() => Update(_adminId, printer.Id, Values((key, HiddenUrl)))),
            $"has no secret '{key}'");

        Assert.Equal(before, Stored(printer.Id));
    }

    [Fact]
    public async Task An_admin_saves_the_secrets_the_connector_declares()
    {
        var created = await Create(_adminId, Values(("apiKey", ApiKey)));
        Assert.Equal(Values(("apiKey", ApiKey)), Saved(created.Id));

        await Update(_adminId, created.Id, Values(("apiKey", "replaced")));
        Assert.Equal(Values(("apiKey", "replaced")), Saved(created.Id));

        var imported = Assert.Single(await Import(_adminId, Values(("apiKey", ApiKey))));
        Assert.Equal(Values(("apiKey", ApiKey)), Saved(imported.Id));
    }

    [Fact]
    public async Task Another_connector_is_checked_by_its_own_secrets()
    {
        var printer = await Create(_adminId, Values(("apiKey", ApiKey)));

        AssertRefused(
            await Assert.ThrowsAsync<ValidationException>(() => Update(_adminId, printer.Id, Values(("apiKey", ApiKey)), OtherConnector)),
            "has no secret 'apiKey'");
        await Update(_adminId, printer.Id, Values(("token", "typed")), OtherConnector);

        Assert.Equal(Values(("token", "typed")), Saved(printer.Id));
    }

    [Fact]
    public async Task The_agent_of_the_printer_decides_which_secrets_there_are()
    {
        var second = _fixture.AddAgent();
        var printer = await Create(_adminId, Values(("apiKey", ApiKey)), agentId: second);

        await Update(_adminId, printer.Id, Values(("apiKey", "replaced")));

        Assert.All(_fixture.Link.Sent, s => Assert.Equal(second, s.AgentId));
        Assert.Equal(2, _fixture.Link.Sent.Count(s => s.Request is GetConnectorsRequest));
    }

    [Fact]
    public async Task An_admin_cannot_save_secrets_while_the_agent_is_offline_but_can_do_the_rest()
    {
        var printer = await Create(_adminId, Values(("apiKey", ApiKey)));
        var before = Stored(printer.Id);
        _fixture.Link.Unreachable.Add(_fixture.AgentId);

        await Assert.ThrowsAsync<AgentUnavailableException>(() => Create(_adminId, Values(("apiKey", ApiKey))));
        await Assert.ThrowsAsync<AgentUnavailableException>(() => Update(_adminId, printer.Id, Values(("apiKey", "replaced"))));
        Assert.Equal(before, Stored(printer.Id));

        await Create(_adminId, Values(("apiKey", "")));
        await Update(_adminId, printer.Id, secrets: null);
        Assert.Equal(Values(("apiKey", ApiKey)), Saved(printer.Id));
        await Update(_adminId, printer.Id, Values(("apiKey", "")));
        Assert.Empty(Saved(printer.Id));
    }

    [Fact]
    public async Task An_admin_cannot_save_secrets_for_a_connector_the_agent_does_not_have()
    {
        AssertRefused(
            await Assert.ThrowsAsync<ValidationException>(() => Create(_adminId, Values(("apiKey", ApiKey)), "acme.missing")),
            "not installed on the agent");

        await Create(_adminId, [], "acme.missing");
    }

    [Fact]
    public async Task An_admin_cannot_save_secrets_for_a_printer_without_an_agent()
    {
        var printer = await Create(_adminId, []);
        _fixture.UnassignPrinter(printer.Id);
        AssertRefused(
            await Assert.ThrowsAsync<ValidationException>(() => Update(_adminId, printer.Id, Values(("apiKey", ApiKey)))), "has no agent");

        // With two agents and none chosen, a new printer has no agent either.
        _fixture.AddAgent();
        AssertRefused(await Assert.ThrowsAsync<ValidationException>(() => Create(_adminId, Values(("apiKey", ApiKey)))), "has no agent");
        await Create(_adminId, []);
    }

    [Fact]
    public async Task An_admin_imports_only_printers_without_secrets_into_a_workspace_without_an_agent()
    {
        RemoveAgent();

        AssertRefused(await Assert.ThrowsAsync<ValidationException>(() => Import(_adminId, Values(("proxy", HiddenUrl)))), "has no agent");
        Assert.Equal(0, PrinterCount());

        Assert.Empty(Assert.Single(await Import(_adminId, secrets: null)).SecretKeys);
    }

    [Theory]
    [InlineData(Role.Admin)]
    [InlineData(Role.Owner)]
    public async Task An_import_checked_by_an_agent_refuses_undeclared_secrets_from_anyone(Role role)
    {
        var userId = role == Role.Owner ? _fixture.UserId : _adminId;

        AssertRefused(await Assert.ThrowsAsync<ValidationException>(() => Import(userId, Values(("url", HiddenUrl)))), "has no secret 'url'");

        Assert.Equal(0, PrinterCount());
    }

    [Fact]
    public async Task An_admin_cannot_have_the_secrets_checked_by_an_agent_of_another_workspace()
    {
        var foreign = _fixture.AddForeignAgent();

        await Assert.ThrowsAsync<ValidationException>(() => Create(_adminId, Values(("apiKey", ApiKey)), agentId: foreign));

        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task An_owner_saves_secrets_without_the_agent_being_asked()
    {
        _fixture.Link.Unreachable.Add(_fixture.AgentId);

        var printer = await Create(_fixture.UserId, Values(("apiKey", ApiKey), ("undeclared", "kept")));
        await Update(_fixture.UserId, printer.Id, Values(("apiKey", "replaced")));
        Assert.Equal(Values(("apiKey", "replaced"), ("undeclared", "kept")), Saved(printer.Id));

        RemoveAgent();
        var imported = Assert.Single(await Import(_fixture.UserId, Values(("undeclared", "kept"))));
        Assert.Equal(Values(("undeclared", "kept")), Saved(imported.Id));
    }

    [Fact]
    public async Task An_undeclared_secret_saved_before_stays_until_the_connection_changes_and_then_must_be_removed()
    {
        var printer = await Create(_fixture.UserId, Values(("apiKey", ApiKey), ("proxy", RealUrl)));

        await Update(_adminId, printer.Id, secrets: null);
        Assert.Equal(Values(("apiKey", ApiKey), ("proxy", RealUrl)), Saved(printer.Id));

        AssertRefused(
            await Assert.ThrowsAsync<ValidationException>(() => Update(_adminId, printer.Id, Values(("apiKey", "replaced"), ("proxy", HiddenUrl)))),
            "has no secret 'proxy'");
        await Update(_adminId, printer.Id, Values(("apiKey", "replaced"), ("proxy", "")));

        Assert.Equal(Values(("apiKey", "replaced")), Saved(printer.Id));
    }
}
