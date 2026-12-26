using OctaGrid.Client.Models;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

public class PrinterFormTests
{
    private static readonly ConnectorDescriptor Bambu = new(
        "octagrid.bambu-mqtt", "Bambu Lab (LAN mode)", "1.0.0", "OctaGrid", ConnectorCapabilities.None,
        [
            new SettingField("url", "Printer address", SettingFieldType.Url),
            new SettingField("apiKey", "Access code", Secret: true),
            new SettingField("serialNumber", "Serial number", Required: false),
        ]);

    private static readonly ConnectorDescriptor Moonraker = new(
        "octagrid.moonraker", "Moonraker (Klipper)", "1.0.0", "OctaGrid", ConnectorCapabilities.None,
        [
            new SettingField("url", "Printer address", SettingFieldType.Url),
            new SettingField("apiKey", "API key", Required: false, Secret: true),
        ]);

    private static readonly ConnectorDescriptor Rich = new(
        "acme.rich", "Rich", "1.0.0", "Acme", ConnectorCapabilities.None,
        [
            new SettingField("port", "Port", SettingFieldType.Number),
            new SettingField("tls", "Use TLS", SettingFieldType.Boolean, Required: false),
            new SettingField("mode", "Mode", SettingFieldType.Choice, DefaultValue: "fast", Choices: ["fast", "slow"]),
        ]);

    private static PrinterViewModel Form(string connectorId = "octagrid.bambu-mqtt", Printer? saved = null, params ConnectorDescriptor[] connectors)
    {
        var printer = saved ?? new Printer { Name = "My printer", ConnectorId = connectorId };
        printer.ConnectorId = connectorId;
        var form = new PrinterViewModel(printer);
        form.SetConnectors(connectors.Length == 0 ? [Bambu, Moonraker] : connectors);
        return form;
    }

    private static SettingFieldViewModel Field(PrinterViewModel form, string key) => form.Fields.Single(f => f.Key == key);

    [Fact]
    public void Builds_one_field_per_declared_setting_in_order()
    {
        var form = Form();

        Assert.Equal(["url", "apiKey", "serialNumber"], form.Fields.Select(f => f.Key));
        Assert.Equal("Printer address", Field(form, "url").Field.Label);
        Assert.Equal("Serial number (optional)", Field(form, "serialNumber").Label);
        Assert.True(Field(form, "apiKey").IsSecretInput);
        Assert.True(Field(form, "url").IsTextInput);
    }

    [Fact]
    public void Fields_start_from_the_saved_values_and_defaults()
    {
        var saved = new Printer
        {
            Name = "P",
            Settings = new Dictionary<string, string> { ["url"] = "10.0.0.2" },
            SavedSecretKeys = ["apiKey"],
        };

        var form = Form("octagrid.bambu-mqtt", saved);

        Assert.Equal("10.0.0.2", Field(form, "url").Value);
        Assert.Equal(string.Empty, Field(form, "serialNumber").Value);
    }

    [Fact]
    public void A_saved_secret_starts_empty_and_is_kept_when_left_empty()
    {
        var saved = new Printer
        {
            Id = Guid.NewGuid(),
            Name = "My printer",
            Settings = new Dictionary<string, string> { ["url"] = "10.0.0.2" },
            SavedSecretKeys = ["apiKey"],
        };

        var form = Form("octagrid.bambu-mqtt", saved);
        var secret = Field(form, "apiKey");

        Assert.Equal(string.Empty, secret.Value);
        Assert.True(secret.HasSavedValue);
        Assert.NotNull(secret.SecretPlaceholder);
        Assert.True(form.ValidateAll());
        Assert.True(form.CanTestConnection());
        Assert.Equal(saved.Id, form.SavedPrinterId);
        Assert.Empty(form.ToPrinter().Secrets);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_saved_setting_that_became_a_secret_is_sent_as_a_secret(bool mustReenterSecrets)
    {
        var saved = new Printer
        {
            Id = Guid.NewGuid(),
            Name = "P",
            Settings = new Dictionary<string, string> { ["url"] = "10.0.0.2", ["apiKey"] = "plain" },
        };
        var form = Form("octagrid.moonraker", saved);
        form.MustReenterSecrets = mustReenterSecrets;

        form.Name = "Renamed";

        var sent = form.ToPrinter();
        Assert.Equal(["url"], sent.Settings.Keys);
        Assert.Equal("plain", Assert.Single(sent.Secrets, s => s.Key == "apiKey").Value);

        // Cleared by the user, it is dropped and not sent as a setting either, also after the connectors are read again.
        Field(form, "apiKey").Value = string.Empty;
        form.SetConnectors([Bambu, Moonraker]);
        Assert.DoesNotContain("apiKey", form.ToPrinter().Settings.Keys);
        Assert.Empty(form.ToPrinter().Secrets);
    }

    [Fact]
    public void A_saved_setting_that_became_a_secret_does_not_carry_over_to_another_connector()
    {
        var saved = new Printer
        {
            Id = Guid.NewGuid(),
            Name = "P",
            Settings = new Dictionary<string, string> { ["url"] = "10.0.0.2", ["apiKey"] = "plain" },
        };
        var form = Form("octagrid.moonraker", saved);

        form.ConnectorId = "octagrid.bambu-mqtt";
        Assert.Equal(string.Empty, Field(form, "apiKey").Value);

        form.ConnectorId = "octagrid.moonraker";
        Assert.Equal("plain", Field(form, "apiKey").Value);

        // What the user typed still carries over.
        Field(form, "apiKey").Value = "typed";
        form.ConnectorId = "octagrid.bambu-mqtt";
        Assert.Equal("typed", Field(form, "apiKey").Value);
    }

    [Theory]
    [InlineData(null, "plain")]
    [InlineData("typed", "")]
    public void A_secret_never_fills_in_a_setting_of_another_connector(string? typed, string afterSwitchingBack)
    {
        var plainKey = new ConnectorDescriptor(
            "acme.plain", "Plain", "1.0.0", "Acme", ConnectorCapabilities.None,
            [new SettingField("url", "Address"), new SettingField("apiKey", "Key name", Required: false)]);
        var saved = new Printer
        {
            Id = Guid.NewGuid(),
            Name = "P",
            Settings = new Dictionary<string, string> { ["url"] = "10.0.0.2" },
        };
        if (typed is null)
        {
            // Saved before the connector declared it as a secret.
            saved.Settings["apiKey"] = "plain";
        }

        var form = Form("octagrid.moonraker", saved, Moonraker, plainKey);
        if (typed is not null)
        {
            Field(form, "apiKey").Value = typed;
        }

        form.ConnectorId = "acme.plain";

        Assert.Equal(string.Empty, Field(form, "apiKey").Value);
        Assert.Equal(["url"], form.ToPrinter().Settings.Keys);
        Assert.Equal("10.0.0.2", Field(form, "url").Value);

        form.ConnectorId = "octagrid.moonraker";
        Assert.Equal(afterSwitchingBack, Field(form, "apiKey").Value);
    }

    [Fact]
    public void A_saved_secret_wins_over_a_saved_setting_with_the_same_key()
    {
        var saved = new Printer
        {
            Id = Guid.NewGuid(),
            Name = "P",
            Settings = new Dictionary<string, string> { ["url"] = "10.0.0.2", ["apiKey"] = "plain" },
            SavedSecretKeys = ["apiKey"],
        };
        var form = Form("octagrid.moonraker", saved);

        Assert.Equal(string.Empty, Field(form, "apiKey").Value);
        Assert.Empty(form.ToPrinter().Secrets);
    }

    [Fact]
    public void Typing_over_a_saved_secret_sends_the_new_value()
    {
        var saved = new Printer
        {
            Id = Guid.NewGuid(),
            Name = "My printer",
            Settings = new Dictionary<string, string> { ["url"] = "10.0.0.2" },
            SavedSecretKeys = ["apiKey"],
        };

        var form = Form("octagrid.bambu-mqtt", saved);
        Field(form, "apiKey").Value = "new-code";

        Assert.Equal("new-code", form.ToPrinter().Secrets["apiKey"]);
    }

    [Fact]
    public void An_optional_saved_secret_can_be_removed_and_a_required_one_cannot()
    {
        var saved = new Printer
        {
            Id = Guid.NewGuid(),
            Name = "My printer",
            Settings = new Dictionary<string, string> { ["url"] = "10.0.0.2" },
            SavedSecretKeys = ["apiKey"],
        };

        var optional = Field(Form("octagrid.moonraker", saved), "apiKey");
        var required = Field(Form("octagrid.bambu-mqtt", saved), "apiKey");
        required.ToggleRemoveSavedValueCommand.Execute(null);

        Assert.True(optional.CanRemoveSavedValue);
        Assert.False(required.CanRemoveSavedValue);
        Assert.False(required.IsSavedValueRemoved);
    }

    [Fact]
    public void Removing_a_saved_secret_sends_it_empty_and_can_be_taken_back()
    {
        var saved = new Printer
        {
            Id = Guid.NewGuid(),
            Name = "My printer",
            Settings = new Dictionary<string, string> { ["url"] = "10.0.0.2" },
            SavedSecretKeys = ["apiKey"],
        };
        var form = Form("octagrid.moonraker", saved);
        var secret = Field(form, "apiKey");
        var keepPlaceholder = secret.SecretPlaceholder;

        secret.ToggleRemoveSavedValueCommand.Execute(null);

        Assert.True(secret.IsSavedValueRemoved);
        Assert.NotEqual(keepPlaceholder, secret.SecretPlaceholder);
        Assert.Equal(string.Empty, form.ToPrinter().Secrets["apiKey"]);
        // The connection test must not fall back to the secret that is being removed.
        Assert.Equal(string.Empty, form.CollectSettings()["apiKey"]);

        secret.ToggleRemoveSavedValueCommand.Execute(null);

        Assert.False(secret.IsSavedValueRemoved);
        Assert.Empty(form.ToPrinter().Secrets);
        Assert.DoesNotContain("apiKey", form.CollectSettings().Keys);
    }

    [Fact]
    public void Typing_a_new_secret_cancels_the_removal()
    {
        var saved = new Printer
        {
            Id = Guid.NewGuid(),
            Name = "My printer",
            Settings = new Dictionary<string, string> { ["url"] = "10.0.0.2" },
            SavedSecretKeys = ["apiKey"],
        };
        var form = Form("octagrid.moonraker", saved);
        var secret = Field(form, "apiKey");
        secret.ToggleRemoveSavedValueCommand.Execute(null);

        secret.Value = "new-key";

        Assert.False(secret.IsSavedValueRemoved);
        Assert.Equal("new-key", form.ToPrinter().Secrets["apiKey"]);
    }

    [Fact]
    public void A_saved_secret_does_not_carry_over_to_another_connector()
    {
        var saved = new Printer
        {
            Id = Guid.NewGuid(),
            Name = "My printer",
            Settings = new Dictionary<string, string> { ["url"] = "10.0.0.2" },
            SavedSecretKeys = ["apiKey"],
        };
        var form = Form("octagrid.bambu-mqtt", saved);

        form.ConnectorId = "octagrid.moonraker";

        Assert.False(Field(form, "apiKey").HasSavedValue);
        Assert.Null(form.SavedPrinterId);
    }

    [Fact]
    public void A_new_printer_has_no_saved_secrets_to_fall_back_on()
    {
        var form = Form();
        Field(form, "url").Value = "192.168.1.9";

        Assert.False(Field(form, "apiKey").HasSavedValue);
        Assert.Null(form.SavedPrinterId);
        Assert.False(form.CanTestConnection());
    }

    [Fact]
    public void Defaults_are_applied_and_booleans_start_false()
    {
        var form = Form("acme.rich", connectors: Rich);

        Assert.Equal("fast", Field(form, "mode").Value);
        Assert.Equal("false", Field(form, "tls").Value);
        Assert.True(Field(form, "tls").IsToggle);
        Assert.True(Field(form, "mode").IsChoice);
        Assert.Equal(["fast", "slow"], Field(form, "mode").Choices);
    }

    [Fact]
    public void Switching_connector_rebuilds_the_fields_and_keeps_shared_values()
    {
        var form = Form();
        Field(form, "url").Value = "192.168.1.9";
        Field(form, "apiKey").Value = "123456";

        form.ConnectorId = "octagrid.moonraker";

        Assert.Equal(["url", "apiKey"], form.Fields.Select(f => f.Key));
        Assert.Equal("192.168.1.9", Field(form, "url").Value);
        Assert.Equal("123456", Field(form, "apiKey").Value);
    }

    [Fact]
    public void ToPrinter_splits_settings_and_secrets_and_leaves_out_empty_values()
    {
        var form = Form();
        Field(form, "url").Value = "  192.168.1.9  ";
        Field(form, "apiKey").Value = "123456";

        var printer = form.ToPrinter();

        Assert.Equal("octagrid.bambu-mqtt", printer.ConnectorId);
        Assert.Equal("My printer", printer.Name);
        Assert.Equal(["url"], printer.Settings.Keys);
        Assert.Equal("192.168.1.9", printer.Settings["url"]);
        Assert.Equal(["apiKey"], printer.Secrets.Keys);
        Assert.Equal("123456", printer.Secrets["apiKey"]);
    }

    [Fact]
    public void An_unavailable_connector_keeps_the_saved_settings()
    {
        var saved = new Printer
        {
            Name = "P",
            Settings = new Dictionary<string, string> { ["url"] = "10.0.0.2" },
            SavedSecretKeys = ["apiKey"],
        };

        var form = Form("octagrid.moonraker", saved, connectors: Bambu);
        var printer = form.ToPrinter();

        Assert.Empty(form.Fields);
        Assert.Null(form.Connector);
        Assert.Equal("10.0.0.2", printer.Settings["url"]);
        // Nothing is sent for the secrets, which leaves the saved ones as they are.
        Assert.Empty(printer.Secrets);
    }

    [Fact]
    public void Validation_flags_missing_required_fields_but_not_optional_ones()
    {
        var form = Form();

        var valid = form.ValidateAll();

        Assert.False(valid);
        Assert.True(Field(form, "url").HasError);
        Assert.True(Field(form, "apiKey").HasError);
        Assert.False(Field(form, "serialNumber").HasError);
    }

    [Fact]
    public void Validation_passes_when_required_fields_are_filled()
    {
        var form = Form();
        Field(form, "url").Value = "192.168.1.9";
        Field(form, "apiKey").Value = "123456";

        Assert.True(form.ValidateAll());
    }

    [Fact]
    public void Editing_a_field_clears_its_message()
    {
        var form = Form();
        form.ValidateAll();

        Field(form, "url").Value = "192.168.1.9";

        Assert.False(Field(form, "url").HasError);
    }

    [Fact]
    public void Numbers_and_choices_are_checked()
    {
        var form = Form("acme.rich", connectors: Rich);
        Field(form, "port").Value = "abc";

        Assert.False(form.ValidateAll());
        Assert.Equal("Enter a number.", Field(form, "port").Error);

        Field(form, "port").Value = "8080";
        Field(form, "mode").Value = "medium";
        Assert.False(form.ValidateAll());
        Assert.False(Field(form, "port").HasError);
        Assert.True(Field(form, "mode").HasError);

        Field(form, "mode").Value = "slow";
        Assert.True(form.ValidateAll());
    }

    [Fact]
    public void The_toggle_bridges_to_the_text_value()
    {
        var form = Form("acme.rich", connectors: Rich);

        Field(form, "tls").BoolValue = true;

        Assert.Equal("true", Field(form, "tls").Value);
        Assert.True(Field(form, "tls").BoolValue);
    }

    [Fact]
    public void Testing_the_connection_needs_a_connector_and_the_required_fields()
    {
        var form = Form();
        Assert.False(form.CanTestConnection());

        Field(form, "url").Value = "192.168.1.9";
        Assert.False(form.CanTestConnection());

        Field(form, "apiKey").Value = "123456";
        Assert.True(form.CanTestConnection());
    }

    [Fact]
    public void Collected_settings_include_secrets_and_skip_empty_values()
    {
        var form = Form();
        Field(form, "url").Value = "192.168.1.9";
        Field(form, "apiKey").Value = "123456";

        var settings = form.CollectSettings();

        Assert.Equal(2, settings.Count);
        Assert.Equal("123456", settings["apiKey"]);
    }

    [Fact]
    public void Editing_a_field_raises_the_fields_changed_event()
    {
        var form = Form();
        var raised = 0;
        form.FieldsChanged += (_, _) => raised++;

        Field(form, "url").Value = "x";

        Assert.Equal(1, raised);
    }

    [Fact]
    public void The_list_shows_the_connector_name_and_its_address_setting()
    {
        var response = new PrinterResponse(
            Guid.NewGuid(), "P", "octagrid.bambu-mqtt",
            new Dictionary<string, string> { ["url"] = "192.168.1.9", ["serialNumber"] = "01P" },
            ["apiKey"],
            true, 3);

        var item = response.ToPrinterListItem(Bambu);

        Assert.Equal("Bambu Lab (LAN mode)", item.ConnectorName);
        Assert.Equal("192.168.1.9", item.Address);
        Assert.Equal(3, item.Version);
    }

    [Fact]
    public void The_list_falls_back_to_the_id_and_a_url_setting_when_the_connector_is_unavailable()
    {
        var response = new PrinterResponse(
            Guid.NewGuid(), "P", "acme.gone",
            new Dictionary<string, string> { ["url"] = "10.0.0.1" },
            [],
            true, 1);

        var item = response.ToPrinterListItem(null);

        Assert.Equal("acme.gone", item.ConnectorName);
        Assert.Equal("10.0.0.1", item.Address);
        Assert.False(item.IsConnectorAvailable);
    }

    [Fact]
    public void The_list_marks_a_printer_as_available_when_its_connector_is_loaded()
    {
        var response = new PrinterResponse(
            Guid.NewGuid(), "P", "octagrid.bambu-mqtt",
            new Dictionary<string, string>(), [], true, 1);

        Assert.True(response.ToPrinterListItem(Bambu).IsConnectorAvailable);
    }

    [Fact]
    public void Address_uses_the_first_non_secret_url_setting()
    {
        var connector = new ConnectorDescriptor(
            "acme.x", "X", "1.0.0", "Acme", ConnectorCapabilities.None,
            [new SettingField("token", "Token", Secret: true), new SettingField("host", "Host", SettingFieldType.Url)]);

        var address = PrinterDisplay.Address(connector, new Dictionary<string, string> { ["host"] = "h.local", ["token"] = "t" });

        Assert.Equal("h.local", address);
    }
}
