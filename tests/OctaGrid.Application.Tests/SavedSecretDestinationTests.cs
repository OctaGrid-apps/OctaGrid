using Microsoft.EntityFrameworkCore;
using OctaGrid.Application.Agents;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Services;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Tests;

/// <summary>
/// Saved secrets do not follow a printer to a new destination for a user who may replace but not read them
/// (<see cref="Role.Admin"/>); a user who may export them (<see cref="Role.Owner"/>) is not asked again.
/// </summary>
public sealed class SavedSecretDestinationTests : IDisposable
{
    private const string Connector = "octagrid.bambu-mqtt";
    private const string SavedUrl = "192.168.1.5";
    private const string NewUrl = "10.0.0.66";
    private const string SavedKey = "saved-key-value";
    private const string SavedToken = "saved-token-value";

    private readonly AgentLinkFixture _fixture = new();
    private readonly Guid _adminId;

    public SavedSecretDestinationTests()
    {
        _adminId = _fixture.AddMember(Role.Admin);
        _fixture.Link.Connectors.Add(new ConnectorDescriptor(
            Connector,
            "Printer",
            "1.0.0",
            "Acme",
            ConnectorCapabilities.None,
            [new SettingField("url", "Address"), new SettingField("apiKey", "API key", Secret: true), new SettingField("token", "Token", Secret: true)]));
    }

    private static CancellationToken None => CancellationToken.None;

    public void Dispose() => _fixture.Dispose();

    private static Dictionary<string, string> Values(params (string Key, string Value)[] values) =>
        values.ToDictionary(v => v.Key, v => v.Value);

    private static Dictionary<string, string> OneSecret() => Values(("apiKey", SavedKey));

    private static Dictionary<string, string> TwoSecrets() => Values(("apiKey", SavedKey), ("token", SavedToken));

    private async Task<Guid> CreatePrinter(Dictionary<string, string> secrets, Dictionary<string, string>? settings = null)
    {
        await using var context = _fixture.NewContext();
        var printer = await _fixture.Printers(context).Create(
            _fixture.UserId,
            _fixture.WorkspaceId,
            new CreatePrinterRequest("Printer", Connector, settings ?? Values(("url", SavedUrl)), secrets),
            None);
        return printer.Id;
    }

    private async Task Update(
        Guid userId, Guid printerId, Dictionary<string, string> settings, Dictionary<string, string>? secrets, string connector = Connector)
    {
        await using var context = _fixture.NewContext();
        await _fixture.Printers(context).Update(userId, printerId, new UpdatePrinterRequest("Renamed", connector, settings, secrets, Stored(printerId).Version), None);
    }

    private async Task Test(Guid userId, Guid printerId, Dictionary<string, string> settings, Guid? agentId = null)
    {
        await using var context = _fixture.NewContext();
        var access = TestAccess.For(context);
        var service = new PrinterCommandsService(
            access, new PrinterRouting(context, access), _fixture.Secrets(context), _fixture.Link, _fixture.Connectors, new PrintStartRecords(context));
        await service.TestConnection(userId, _fixture.WorkspaceId, Connector, settings, printerId, agentId, None);
    }

    private IReadOnlyDictionary<string, string> TestedWith() =>
        Assert.Single(_fixture.Link.Sent.Select(s => s.Request).OfType<TestConnectionRequest>()).Settings;

    /// <summary>What the printer's agent is given: its settings and secrets together.</summary>
    private async Task<IReadOnlyDictionary<string, string>> Pushed()
    {
        await using var context = _fixture.NewContext();
        return Assert.Single(await _fixture.Profiles(context).ForAgent(_fixture.AgentId, None)).Settings;
    }

    private (string Name, string Settings, string? Secrets, long Version, int Events) Stored(Guid printerId)
    {
        using var context = _fixture.NewContext();
        var printer = context.Printers.AsNoTracking().Single(p => p.Id == printerId);
        return (printer.Name, string.Join(";", printer.Settings.Select(s => $"{s.Key}={s.Value}")), printer.ProtectedSecrets, printer.Version, context.OutboxMessages.Count());
    }

    private static void AssertAsksAgain(ValidationException error)
    {
        var text = error + string.Concat(error.Failures.Values.SelectMany(m => m));
        Assert.Contains("again", text);
        Assert.DoesNotContain(SavedKey, text);
        Assert.DoesNotContain(SavedToken, text);
    }

    public static TheoryData<Dictionary<string, string>> OtherDestinations() =>
    [
        Values(("url", NewUrl), ("serialNumber", "01P")),
        Values(("url", SavedUrl), ("serialNumber", "99X")),
        Values(("url", SavedUrl)),
        Values(("url", SavedUrl), ("serialNumber", "01P"), ("proxy", NewUrl)),
        Values(("url", SavedUrl), ("URL", NewUrl), ("serialNumber", "01P")),
    ];

    [Theory]
    [MemberData(nameof(OtherDestinations))]
    public async Task An_admin_cannot_change_where_a_saved_secret_goes(Dictionary<string, string> settings)
    {
        var printerId = await CreatePrinter(OneSecret(), Values(("url", SavedUrl), ("serialNumber", "01P")));
        var before = Stored(printerId);

        AssertAsksAgain(await Assert.ThrowsAsync<ValidationException>(() => Update(_adminId, printerId, settings, secrets: null)));

        Assert.Equal(before, Stored(printerId));
    }

    [Theory]
    [MemberData(nameof(OtherDestinations))]
    public async Task An_admin_cannot_test_another_destination_with_a_saved_secret(Dictionary<string, string> settings)
    {
        var printerId = await CreatePrinter(OneSecret(), Values(("url", SavedUrl), ("serialNumber", "01P")));

        AssertAsksAgain(await Assert.ThrowsAsync<ValidationException>(() => Test(_adminId, printerId, settings)));

        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task An_owner_changes_and_tests_the_destination_without_entering_the_secret_again()
    {
        var printerId = await CreatePrinter(OneSecret());

        await Test(_fixture.UserId, printerId, Values(("url", NewUrl)));
        await Update(_fixture.UserId, printerId, Values(("url", NewUrl)), secrets: null);

        Assert.Equal(Values(("apiKey", SavedKey), ("url", NewUrl)), TestedWith());
        Assert.Equal(Values(("url", NewUrl), ("apiKey", SavedKey)), await Pushed());
    }

    [Fact]
    public async Task An_admin_changes_and_tests_a_printer_whose_destination_stays()
    {
        var printerId = await CreatePrinter(OneSecret());

        await Test(_adminId, printerId, Values(("url", SavedUrl)));
        await Update(_adminId, printerId, Values(("url", SavedUrl)), secrets: null);

        Assert.Equal(SavedKey, TestedWith()["apiKey"]);
        Assert.Equal(SavedKey, (await Pushed())["apiKey"]);
        Assert.Equal("Renamed", Stored(printerId).Name);
    }

    [Fact]
    public async Task Spaces_around_a_value_and_empty_values_are_not_another_destination()
    {
        // An import keeps such values; the form trims them and leaves the empty ones out.
        var printerId = await CreatePrinter(OneSecret(), Values(("url", $" {SavedUrl} "), ("serialNumber", "")));

        await Test(_adminId, printerId, Values(("url", SavedUrl)));
        await Update(_adminId, printerId, Values(("url", SavedUrl)), secrets: null);

        Assert.Equal(SavedKey, TestedWith()["apiKey"]);
        Assert.Equal(SavedKey, (await Pushed())["apiKey"]);
    }

    [Fact]
    public async Task An_admin_changes_the_destination_with_a_newly_entered_secret()
    {
        var printerId = await CreatePrinter(OneSecret());

        await Test(_adminId, printerId, Values(("url", NewUrl), ("apiKey", "typed")));
        await Update(_adminId, printerId, Values(("url", NewUrl)), Values(("apiKey", "typed")));

        Assert.Equal(Values(("apiKey", "typed"), ("url", NewUrl)), TestedWith());
        Assert.Equal(Values(("url", NewUrl), ("apiKey", "typed")), await Pushed());
    }

    [Fact]
    public async Task An_admin_changes_the_destination_while_removing_the_secret()
    {
        var printerId = await CreatePrinter(OneSecret());

        await Test(_adminId, printerId, Values(("url", NewUrl), ("apiKey", "")));
        await Update(_adminId, printerId, Values(("url", NewUrl)), Values(("apiKey", "")));

        Assert.Equal(Values(("url", NewUrl)), TestedWith());
        Assert.Equal(Values(("url", NewUrl)), await Pushed());
    }

    [Fact]
    public async Task A_printer_without_saved_secrets_has_nothing_to_enter_again()
    {
        var printerId = await CreatePrinter([]);

        await Test(_adminId, printerId, Values(("url", NewUrl)));
        await Update(_adminId, printerId, Values(("url", NewUrl)), secrets: null);

        Assert.Equal(Values(("url", NewUrl)), TestedWith());
        Assert.Equal(Values(("url", NewUrl)), await Pushed());
    }

    [Fact]
    public async Task Entering_one_of_several_secrets_does_not_take_the_others_along()
    {
        var printerId = await CreatePrinter(TwoSecrets());
        var before = Stored(printerId);

        AssertAsksAgain(await Assert.ThrowsAsync<ValidationException>(
            () => Update(_adminId, printerId, Values(("url", NewUrl)), Values(("apiKey", "typed")))));
        AssertAsksAgain(await Assert.ThrowsAsync<ValidationException>(
            () => Test(_adminId, printerId, Values(("url", NewUrl), ("apiKey", "typed")))));

        Assert.Equal(before, Stored(printerId));
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task Entering_or_removing_every_secret_allows_another_destination()
    {
        var printerId = await CreatePrinter(TwoSecrets());

        await Test(_adminId, printerId, Values(("url", NewUrl), ("apiKey", "typed"), ("token", "")));
        await Update(_adminId, printerId, Values(("url", NewUrl)), Values(("apiKey", "typed"), ("token", "")));

        Assert.Equal(Values(("apiKey", "typed"), ("url", NewUrl)), TestedWith());
        Assert.Equal(Values(("url", NewUrl), ("apiKey", "typed")), await Pushed());
    }

    [Fact]
    public async Task A_secret_entered_under_a_differently_cased_key_does_not_replace_the_saved_one()
    {
        var printerId = await CreatePrinter(OneSecret());
        var typed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["APIKEY"] = "typed" };

        AssertAsksAgain(await Assert.ThrowsAsync<ValidationException>(() => Update(_adminId, printerId, Values(("url", NewUrl)), typed)));
    }

    [Theory]
    [InlineData("url", NewUrl)]
    [InlineData("proxy", NewUrl)]
    [InlineData("url", " ")]
    public async Task An_admin_cannot_change_the_destination_through_a_secret_that_was_not_saved_before(string key, string value)
    {
        // The agent gets settings and secrets together, and a secret wins over a setting with the same key.
        var printerId = await CreatePrinter(OneSecret());
        var before = Stored(printerId);

        AssertAsksAgain(await Assert.ThrowsAsync<ValidationException>(
            () => Update(_adminId, printerId, Values(("url", SavedUrl)), Values((key, value)))));

        Assert.Equal(before, Stored(printerId));
    }

    [Theory]
    [InlineData("typed")]
    [InlineData("")]
    public async Task An_admin_cannot_change_one_secret_while_another_is_kept(string value)
    {
        // Only the connector knows whether one of its secrets, such as a webhook address, decides where another one goes.
        var printerId = await CreatePrinter(TwoSecrets());
        var before = Stored(printerId);

        AssertAsksAgain(await Assert.ThrowsAsync<ValidationException>(
            () => Update(_adminId, printerId, Values(("url", SavedUrl)), Values(("apiKey", value)))));
        AssertAsksAgain(await Assert.ThrowsAsync<ValidationException>(
            () => Test(_adminId, printerId, Values(("url", SavedUrl), ("apiKey", value)))));

        Assert.Equal(before, Stored(printerId));
        Assert.Empty(_fixture.Link.Sent);
    }

    [Theory]
    [InlineData(NewUrl)]
    [InlineData("")]
    public async Task An_address_saved_as_a_secret_beforehand_does_not_redirect_a_secret_entered_later(string value)
    {
        // An admin cannot save such a secret (UndeclaredSecretTests), but a printer saved earlier may have one.
        var printerId = await CreatePrinter(Values(("url", SavedUrl)));
        await Update(_fixture.UserId, printerId, Values(("url", SavedUrl)), OneSecret());
        var before = Stored(printerId);

        AssertAsksAgain(await Assert.ThrowsAsync<ValidationException>(
            () => Update(_adminId, printerId, Values(("url", SavedUrl)), Values(("url", value)))));
        AssertAsksAgain(await Assert.ThrowsAsync<ValidationException>(
            () => Update(_adminId, printerId, Values(("url", NewUrl)), secrets: null)));
        AssertAsksAgain(await Assert.ThrowsAsync<ValidationException>(
            () => Test(_adminId, printerId, Values(("url", NewUrl)))));

        Assert.Equal(before, Stored(printerId));
        Assert.Empty(_fixture.Link.Sent);
    }

    [Fact]
    public async Task An_owner_replaces_one_of_several_secrets()
    {
        var printerId = await CreatePrinter(TwoSecrets());

        await Update(_fixture.UserId, printerId, Values(("url", SavedUrl)), Values(("apiKey", "typed")));

        Assert.Equal(Values(("url", SavedUrl), ("apiKey", "typed"), ("token", SavedToken)), await Pushed());
    }

    [Fact]
    public async Task Another_connector_still_starts_without_the_saved_secrets()
    {
        var printerId = await CreatePrinter(OneSecret());

        await Update(_adminId, printerId, Values(("url", NewUrl)), secrets: null, connector: "octagrid.moonraker");

        Assert.Equal(Values(("url", NewUrl)), await Pushed());
    }

    [Fact]
    public async Task An_admin_renames_a_printer_with_a_setting_that_is_also_saved_as_a_secret()
    {
        var printerId = await CreatePrinter(Values(("apiKey", SavedKey), ("url", SavedUrl)));
        var secrets = Stored(printerId).Secrets;

        await Update(_adminId, printerId, Values(("url", SavedUrl)), secrets: null);

        Assert.Equal("Renamed", Stored(printerId).Name);
        Assert.Equal(secrets, Stored(printerId).Secrets);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Secrets_that_cannot_be_read_are_not_erased_by_a_changed_destination(string? key)
    {
        // The key they were encrypted with may come back, and with it the secrets.
        var printerId = await CreatePrinter(OneSecret());
        await MakeUnreadable(printerId);

        await Update(_adminId, printerId, Values(("url", SavedUrl)), secrets: null);
        var before = Stored(printerId);
        Assert.Equal("unreadable", before.Secrets);

        AssertAsksAgain(await Assert.ThrowsAsync<ValidationException>(
            () => Update(_adminId, printerId, Values(("url", NewUrl)), key is null ? null : Values(("apiKey", key)))));
        Assert.Equal(before, Stored(printerId));

        await Update(_fixture.UserId, printerId, Values(("url", NewUrl)), secrets: null);
        Assert.Equal("unreadable", Stored(printerId).Secrets);
    }

    [Fact]
    public async Task An_admin_replaces_secrets_that_cannot_be_read_for_another_destination()
    {
        var printerId = await CreatePrinter(OneSecret());
        await MakeUnreadable(printerId);

        await Update(_adminId, printerId, Values(("url", NewUrl)), Values(("apiKey", "typed")));

        Assert.Equal(Values(("url", NewUrl), ("apiKey", "typed")), await Pushed());
    }

    private async Task MakeUnreadable(Guid printerId)
    {
        await using var context = _fixture.NewContext();
        context.Printers.Single(p => p.Id == printerId).StoreSecrets("unreadable");
        await context.SaveChangesAsync(None);
    }

    [Fact]
    public async Task An_admin_cannot_send_a_saved_secret_to_an_agent_of_another_workspace()
    {
        var printerId = await CreatePrinter(OneSecret());
        _fixture.UnassignPrinter(printerId);
        var foreignAgent = _fixture.AddForeignAgent();
        await using (var context = _fixture.NewContext())
        {
            var foreignWorkspace = context.Agents.Single(a => a.Id == foreignAgent).WorkspaceId;
            TestData.AddMember(context, foreignWorkspace, _adminId, Role.Owner);
        }

        AssertAsksAgain(await Assert.ThrowsAsync<ValidationException>(
            () => Test(_adminId, printerId, Values(("url", SavedUrl)), foreignAgent)));
        Assert.Empty(_fixture.Link.Sent);

        await Test(_adminId, printerId, Values(("url", SavedUrl), ("apiKey", "typed")), foreignAgent);
        Assert.Equal("typed", TestedWith()["apiKey"]);
    }

    [Fact]
    public async Task An_admin_tests_a_printer_without_an_agent_on_one_of_its_own_workspace()
    {
        var printerId = await CreatePrinter(OneSecret());
        _fixture.UnassignPrinter(printerId);

        await Test(_adminId, printerId, Values(("url", SavedUrl)), _fixture.AgentId);

        Assert.Equal(SavedKey, TestedWith()["apiKey"]);
    }
}
