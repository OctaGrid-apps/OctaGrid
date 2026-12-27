using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Client.Tests;

/// <summary>The import dialog: the agent it uses, which printers it offers, the names it shows and what it asks for.</summary>
public class PrinterImportTests
{
    private static readonly ConnectorDescriptor Bambu = new(
        "octagrid.bambu-mqtt", "Bambu Lab (LAN mode)", "1.0.0", "OctaGrid", ConnectorCapabilities.None,
        [
            new SettingField("url", "Printer address", SettingFieldType.Url),
            new SettingField("apiKey", "Access code", Secret: true),
            new SettingField("token", "Cloud token", Required: false, Secret: true),
        ]);

    // A later version: it added a required setting with a default and dropped none.
    private static readonly ConnectorDescriptor BambuWithMode = Bambu with
    {
        Version = "2.0.0",
        Settings = [.. Bambu.Settings, new SettingField("mode", "Mode", SettingFieldType.Choice, DefaultValue: "lan", Choices: ["lan", "cloud"])],
    };

    private static readonly UserPrinterAction Home = new(Guid.Empty, "Home", "G28", PrinterActionDanger.Medium, [UniversalPrinterState.Idle]);

    private static readonly ImportAgentChoice Office = new(Guid.NewGuid(), "Office");
    private static readonly ImportAgentChoice Garage = new(Guid.NewGuid(), "Garage");

    private static PrinterProfileEntry Entry(string name, string connectorId = "octagrid.bambu-mqtt", Dictionary<string, string>? secrets = null, Dictionary<string, string>? settings = null) =>
        new(name, connectorId, settings ?? new Dictionary<string, string> { ["url"] = "10.0.0.5" }, secrets);

    private static ImportPrintersViewModel Dialog(IEnumerable<string> existing, params PrinterProfileEntry[] entries) =>
        Dialog(existing, [], _ => [Bambu], entries);

    private static ImportPrintersViewModel Dialog(
        IEnumerable<string> existing, IReadOnlyList<ImportAgentChoice> agents, Func<Guid?, IReadOnlyList<ConnectorDescriptor>> connectors, params PrinterProfileEntry[] entries) =>
        new(new PrinterProfilesFile(PrinterProfilesFile.FormatName, PrinterProfilesFile.CurrentVersion, DateTimeOffset.UnixEpoch, entries), existing, agents, connectors);

    [Fact]
    public void Names_stay_as_in_the_file_and_the_ones_in_use_are_pointed_out()
    {
        var dialog = Dialog(["X1C"], Entry("X1C"), Entry("x1c"), Entry("P1S"));

        Assert.Equal(["X1C", "x1c", "P1S"], dialog.Printers.Select(p => p.Name));
        Assert.Equal([true, true, false], dialog.Printers.Select(p => p.IsNameInUse));
    }

    [Fact]
    public void The_note_about_a_name_in_use_follows_what_is_typed()
    {
        var row = Dialog(["X1C"], Entry("P1S")).Printers.Single();
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        row.Name = " x1c ";
        Assert.True(row.IsNameInUse);
        Assert.Contains(nameof(row.IsNameInUse), changed);

        row.Name = "X1C left";
        Assert.False(row.IsNameInUse);
    }

    [Fact]
    public void Only_the_secrets_the_file_lacks_are_asked_for_and_the_typed_ones_are_added()
    {
        var dialog = Dialog([], Entry("X1C", secrets: new() { ["apiKey"] = "12345678" }));
        var row = dialog.Printers.Single();

        Assert.Equal(["url", "token"], row.Fields.Select(f => f.Key));
        row.Fields.Single(f => f.Key == "token").Value = "abc";

        var entry = row.ToEntry();
        Assert.Equal("12345678", entry.Secrets!["apiKey"]);
        Assert.Equal("abc", entry.Secrets["token"]);
        Assert.Equal("10.0.0.5", entry.Settings["url"]);
    }

    [Fact]
    public void The_settings_follow_the_connector_as_it_is_now_not_as_the_file_had_them()
    {
        var old = Entry("X1C", settings: new() { ["url"] = "10.0.0.5", ["retired"] = "1" }, secrets: new() { ["apiKey"] = "12345678" });
        var row = Dialog([], [], _ => [BambuWithMode], old).Printers.Single();

        Assert.Equal("lan", row.Fields.Single(f => f.Key == "mode").Value);
        var entry = row.ToEntry();
        Assert.Equal(new Dictionary<string, string> { ["url"] = "10.0.0.5", ["mode"] = "lan" }, entry.Settings);
    }

    [Fact]
    public void Choosing_another_agent_asks_by_its_connectors_and_keeps_what_was_named()
    {
        var connectors = new Dictionary<Guid, IReadOnlyList<ConnectorDescriptor>> { [Office.Id] = [Bambu], [Garage.Id] = [] };
        var dialog = Dialog([], [Office, Garage], id => connectors[id!.Value], Entry("X1C"));
        Assert.True(dialog.IsAgentChoiceVisible);
        Assert.Equal(Office, dialog.SelectedAgent);
        dialog.Printers[0].Name = "Renamed";

        dialog.SelectedAgent = Garage;

        var row = dialog.Printers.Single();
        Assert.Equal("Renamed", row.Name);
        Assert.False(row.IsConnectorAvailable);
        Assert.False(row.IsSelected);
    }

    [Fact]
    public void A_printer_whose_connector_is_missing_is_not_chosen_and_asks_for_nothing()
    {
        var row = Dialog([], Entry("Voron", "acme.unknown")).Printers.Single();

        Assert.False(row.IsConnectorAvailable);
        Assert.False(row.IsSelected);
        Assert.Empty(row.Fields);
        Assert.Equal("acme.unknown", row.ConnectorName);
    }

    [Fact]
    public void Confirming_shows_what_is_wrong_and_keeps_the_dialog_open()
    {
        var dialog = Dialog(["Taken"], Entry("A"), Entry("B"));
        dialog.Printers[0].Name = "Taken";
        dialog.Printers[1].Name = " ";

        // A valid choice closes the dialog, which needs a window; an invalid one returns before that.
        dialog.ConfirmCommand.Execute(null);

        Assert.Null(dialog.Printers[0].NameError);
        Assert.Equal("Enter a name.", dialog.Printers[1].NameError);
        Assert.All(dialog.Printers, p => Assert.Equal("This field is required.", p.Fields.Single(f => f.Key == "apiKey").Error));
    }

    [Theory]
    [InlineData(true, true, true, null)]
    [InlineData(true, false, false, "Expert mode is off")]
    [InlineData(false, true, false, "you may not send commands")]
    public void Custom_actions_are_offered_only_to_those_who_may_edit_them(bool maySend, bool expert, bool offered, string? reason)
    {
        var dialog = WithActions(maySend, expert, Entry("X1C") with { Actions = [Home, Home] });

        Assert.Equal(offered, dialog.CanIncludeActions);
        Assert.Equal(offered, dialog.IncludeActions);
        Assert.Equal(reason is not null, dialog.AreActionsLeftOut);
        Assert.Contains(reason ?? string.Empty, dialog.ActionsLeftOutText ?? string.Empty);
        Assert.Equal("2 custom actions in the file", dialog.Printers.Single().ActionsText);
    }

    [Fact]
    public void A_file_without_custom_actions_says_nothing_about_them()
    {
        var dialog = WithActions(maySend: false, expert: false, Entry("X1C"));

        Assert.False(dialog.HasActions);
        Assert.False(dialog.CanIncludeActions);
        Assert.False(dialog.AreActionsLeftOut);
        Assert.False(dialog.Printers.Single().HasActions);
    }

    [Fact]
    public void A_printer_gets_its_custom_actions_only_when_they_are_included()
    {
        var available = Dialog([], Entry("X1C") with { Actions = [Home] }).Printers.Single();
        var unavailable = Dialog([], Entry("Voron", "acme.unknown") with { Actions = [Home] }).Printers.Single();

        Assert.Equal([Home], available.ToEntry(includeActions: true).Actions);
        Assert.Equal([Home], unavailable.ToEntry(includeActions: true).Actions);
        Assert.Null(available.ToEntry(includeActions: false).Actions);
        Assert.Null(unavailable.ToEntry(includeActions: false).Actions);
    }

    private static ImportPrintersViewModel WithActions(bool maySend, bool expert, PrinterProfileEntry entry) => new(
        new PrinterProfilesFile(PrinterProfilesFile.FormatName, PrinterProfilesFile.CurrentVersion, DateTimeOffset.UnixEpoch, [entry]),
        [],
        [],
        _ => [Bambu],
        PermissionsWith(maySend ? [Permission.ManagePrinters, Permission.SendCommands] : [Permission.ManagePrinters]),
        expert);

    internal static WorkspacePermissions PermissionsWith(params Permission[] granted) =>
        new(new ApplicationState(new InMemorySettingsStore()) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = granted } });

    [Fact]
    public void Nothing_chosen_cannot_be_confirmed()
    {
        var dialog = Dialog([], Entry("A"));

        dialog.Printers[0].IsSelected = false;

        Assert.False(dialog.ConfirmCommand.CanExecute(null));
    }
}
