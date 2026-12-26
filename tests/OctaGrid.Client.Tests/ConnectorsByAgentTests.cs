using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>
/// Agents update their extensions independently, so one connector id can mean different capabilities on two agents.
/// A printer's card shows what its own agent's connector can do.
/// </summary>
[Collection(UiCollection.Name)]
public class ConnectorsByAgentTests
{
    private const string Acme = "acme.printer";
    private static readonly string[] SourceArray = ["On older", "On newer", "On agent without it", "Unassigned"];

    [Fact]
    public async Task Each_printer_card_shows_the_controls_its_own_agent_offers()
    {
        var older = Guid.NewGuid();
        var newer = Guid.NewGuid();
        var without = Guid.NewGuid();
        var design = new DesignOctaGridClient();
        var catalog = new ConnectorCatalog(new DesignPrinterCommandsClient(), design);
        catalog.Set(older, [Descriptor("Acme 1.0", ConnectorCapabilities.None)]);
        catalog.Set(newer, [Descriptor("Acme 2.0", ConnectorCapabilities.Console | ConnectorCapabilities.ConsoleCommands)]);
        catalog.Set(without, []);

        var printers = new DashboardFilterTests.FakePrintersClient();
        printers.Printers.AddRange([Printer("On older", older), Printer("On newer", newer), Printer("On agent without it", without), Printer("Unassigned", null)]);
        var settings = new InMemorySettingsStore();
        var dashboard = new DashboardsViewModel(
            design,
            printers,
            new ApplicationState(settings) { SelectedWorkspace = new Workspace { Id = DesignOctaGridClient.DefaultWorkspaceId, Name = "Default" } },
            new DesignPrinterCommandsClient(),
            new ByteArrayImageCache(),
            settings,
            connectors: catalog);

        await dashboard.LoadDataCommand.ExecuteAsync(null);

        var cards = dashboard.Printers.ToDictionary(card => card.Item.Name);
        Assert.Equal(
            [
                ("On older", true, "Acme 1.0", false, false),
                ("On newer", true, "Acme 2.0", true, true),
                ("On agent without it", false, Acme, false, false),
                ("Unassigned", false, Acme, false, false),
            ],
SourceArray.Select(name => (
                name,
                cards[name].Item.IsConnectorAvailable,
                cards[name].ConnectorName,
                cards[name].SupportsConsole,
                cards[name].SupportsConsoleCommands)));
    }

    [Fact]
    public async Task Another_agents_description_does_not_turn_a_saved_setting_into_a_secret()
    {
        var catalog = new ConnectorCatalog(new DesignPrinterCommandsClient(), new DesignOctaGridClient());
        catalog.Set(Guid.NewGuid(), [Descriptor("Acme 2.0", ConnectorCapabilities.None) with { Settings = [new SettingField("token", "Token", Secret: true)] }]);
        var saved = new Printer
        {
            Id = Guid.NewGuid(),
            Name = "P",
            ConnectorId = Acme,
            Settings = new Dictionary<string, string> { ["token"] = "plain" },
        };

        var sent = await HeadlessUi.Run(() =>
            new EditPrinterViewModel(
                new PrinterViewModel(saved), Guid.NewGuid(), new DesignPrinterCommandsClient(), catalog, agentId: Guid.NewGuid()).Item.ToPrinter());

        Assert.Equal(Acme, sent.ConnectorId);
        Assert.Equal(saved.Settings, sent.Settings);
        Assert.Empty(sent.Secrets);
    }

    private static ConnectorDescriptor Descriptor(string name, ConnectorCapabilities capabilities) =>
        new(Acme, name, "1.0.0", "Acme", capabilities, []);

    private static PrinterResponse Printer(string name, Guid? agentId) =>
        new(Guid.NewGuid(), name, Acme, new Dictionary<string, string>(), [], true, 1, agentId);
}
