using OctaGrid.Client.Models;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Tests;

public class UnencryptedSecretWarningTests
{
    private static PrinterViewModel Form(IReadOnlyList<string>? encryptedSchemes, string address = "", bool savedSecret = false)
    {
        var printer = new Printer
        {
            Id = Guid.NewGuid(),
            Name = "My printer",
            ConnectorId = "acme.one",
            Settings = new Dictionary<string, string> { ["host"] = address },
            SavedSecretKeys = savedSecret ? ["token"] : [],
        };
        var form = new PrinterViewModel(printer);
        form.SetConnectors([Connector("acme.one", encryptedSchemes), Connector("acme.other", null)]);
        return form;
    }

    private static ConnectorDescriptor Connector(string id, IReadOnlyList<string>? encryptedSchemes) =>
        new(id, "One", "1.0.0", "Acme", ConnectorCapabilities.None,
        [
            new SettingField("host", "Address", SettingFieldType.Url) { EncryptedSchemes = encryptedSchemes },
            new SettingField("token", "Token", Required: false, Secret: true),
        ]);

    private static SettingFieldViewModel Field(PrinterViewModel form, string key) => form.Fields.Single(f => f.Key == key);

    [Theory]
    [InlineData("192.168.1.20:7125", true)]
    [InlineData("http://printer.local", true)]
    [InlineData("https.local", true)]
    [InlineData("https://printer.local", false)]
    [InlineData(" WSS://printer.local ", false)]
    [InlineData("", false)]
    public void A_typed_secret_warns_when_the_address_is_not_encrypted(string address, bool warns)
    {
        var form = Form(["https", "wss"]);
        Field(form, "token").Value = "typed-secret";
        Field(form, "host").Value = address;

        Assert.Equal(warns, Field(form, "token").HasWarning);
        Assert.DoesNotContain("typed-secret", Field(form, "token").Warning ?? string.Empty);
        Assert.False(Field(form, "host").HasWarning);
        Assert.Equal(address.Length > 0, form.ValidateAll());
    }

    [Fact]
    public void A_saved_secret_warns_at_once_until_it_is_removed()
    {
        var form = Form(["https"], "printer.local", savedSecret: true);
        var token = Field(form, "token");
        Assert.True(token.HasWarning);

        token.ToggleRemoveSavedValueCommand.Execute(null);
        Assert.False(token.HasWarning);

        token.ToggleRemoveSavedValueCommand.Execute(null);
        Assert.True(token.HasWarning);
    }

    [Fact]
    public void Without_a_secret_there_is_nothing_to_warn_about()
    {
        Assert.False(Field(Form(["https"], "printer.local"), "token").HasWarning);
    }

    [Fact]
    public void A_connector_that_declares_no_encrypted_schemes_never_warns()
    {
        Assert.False(Field(Form(encryptedSchemes: null, "printer.local", savedSecret: true), "token").HasWarning);
        Assert.False(Field(Form(encryptedSchemes: [], "printer.local", savedSecret: true), "token").HasWarning);
    }

    [Fact]
    public void The_printers_own_agent_decides_whether_its_connector_warns()
    {
        // Agents may have different versions of a connector; the picker lists the one of the agent with the lowest id.
        var older = new Guid("00000000-0000-0000-0000-000000000001");
        var newer = new Guid("00000000-0000-0000-0000-000000000002");
        var commands = new PrinterPageTabsTests.FakeCommands();
        commands.ConnectorList.Clear();
        var catalog = commands.Catalog();
        catalog.Set(older, [Connector("acme.one", null), Connector("acme.other", null)]);
        catalog.Set(newer, [Connector("acme.one", ["https"])]);

        bool Warns(Guid? agentId)
        {
            var form = Form(null, "printer.local", savedSecret: true);
            var dialog = new EditPrinterViewModel(form, Guid.NewGuid(), commands, catalog, agentId: agentId);
            Assert.Equal(["acme.one", "acme.other"], dialog.Connectors.Select(c => c.Id));
            return Field(form, "token").HasWarning;
        }

        Assert.True(Warns(newer));
        Assert.False(Warns(older));
        Assert.False(Warns(null));
    }

    [Fact]
    public void Choosing_another_connector_applies_what_that_one_declares()
    {
        var form = Form(["https"], "printer.local");
        Field(form, "token").Value = "typed";
        Assert.True(Field(form, "token").HasWarning);

        form.ConnectorId = "acme.other";

        Assert.Equal("typed", Field(form, "token").Value);
        Assert.False(Field(form, "token").HasWarning);
    }
}
