using OctaGrid.Client.Models;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.Tests;

/// <summary>Filling in the Add printer dialog from a printer found on the network.</summary>
public class EditPrinterDiscoveryTests
{
    private static readonly ConnectorDescriptor Bambu = new(
        "acme.bambu", "Bambu Lab (LAN mode)", "1.0.0", "Tests", ConnectorCapabilities.Discovery,
        [
            new SettingField("url", "Printer address", SettingFieldType.Url),
            new SettingField("apiKey", "Access code", Secret: true),
            new SettingField("serialNumber", "Serial number", Required: false),
        ]);

    private static readonly ConnectorDescriptor Klipper = new(
        "acme.klipper", "Klipper", "1.0.0", "Tests", ConnectorCapabilities.None,
        [new SettingField("url", "Printer address", SettingFieldType.Url)]);
    private static readonly string[] Expected = ["H2d"];
    private static readonly string[] ExpectedR = ["Office"];
    private static readonly string[] ExpectedArray = ["Farm 07"];

    private static DiscoveredPrinter Found(string name, string address, string serial) =>
        new("acme.bambu", name, address, "N7", new Dictionary<string, string> { ["url"] = address, ["serialNumber"] = serial });

    private static EditPrinterViewModel Dialog(PrinterPageTabsTests.FakeCommands commands, params ConnectorDescriptor[] connectors)
    {
        commands.ConnectorList.AddRange(connectors);
        return new EditPrinterViewModel(new PrinterViewModel(new Printer()), Guid.NewGuid(), commands, commands.Catalog());
    }

    private static string? Field(EditPrinterViewModel dialog, string key) => dialog.Item.Fields.Single(f => f.Key == key).Value;

    [Fact]
    public async Task Choosing_a_found_printer_fills_in_its_connector_settings_and_name_but_not_the_access_code()
    {
        var commands = new PrinterPageTabsTests.FakeCommands
        {
            Discover = _ => Task.FromResult<IReadOnlyList<DiscoveredPrinter>>([Found("Workshop P2S", "192.168.1.102", "22E8BJ620700748")]),
        };
        var dialog = Dialog(commands, Klipper, Bambu);
        dialog.Item.Fields.Single(f => f.Key == "url").Value = "10.0.0.9";

        await dialog.DiscoverPrintersCommand.ExecuteAsync(null);
        var found = Assert.Single(dialog.DiscoveredPrinters);
        dialog.SelectedDiscoveredPrinter = found;

        Assert.Equal("N7 · 192.168.1.102 · Bambu Lab (LAN mode)", found.Detail);
        Assert.Equal("acme.bambu", dialog.Item.ConnectorId);
        Assert.Equal("192.168.1.102", Field(dialog, "url"));
        Assert.Equal("22E8BJ620700748", Field(dialog, "serialNumber"));
        Assert.Equal(string.Empty, Field(dialog, "apiKey"));
        Assert.Equal("Workshop P2S", dialog.Item.Name);
        Assert.False(dialog.HasDiscoveryMessage);
    }

    [Fact]
    public async Task Choosing_another_found_printer_replaces_the_name_it_filled_in_but_not_one_the_user_typed()
    {
        var commands = new PrinterPageTabsTests.FakeCommands
        {
            Discover = _ => Task.FromResult<IReadOnlyList<DiscoveredPrinter>>(
            [
                Found("Workshop P2S", "192.168.1.102", "22E8BJ620700748"),
                Found("Workshop H2D", "192.168.1.115", "0948DB5C0700060"),
            ]),
        };
        var dialog = Dialog(commands, Bambu);
        await dialog.DiscoverPrintersCommand.ExecuteAsync(null);

        dialog.SelectedDiscoveredPrinter = dialog.DiscoveredPrinters[0];
        dialog.SelectedDiscoveredPrinter = dialog.DiscoveredPrinters[1];
        Assert.Equal("Workshop H2D", dialog.Item.Name);

        dialog.Item.Name = "Garage";
        dialog.SelectedDiscoveredPrinter = dialog.DiscoveredPrinters[0];
        Assert.Equal("Garage", dialog.Item.Name);
        Assert.Equal("192.168.1.102", Field(dialog, "url"));
    }

    [Fact]
    public async Task A_search_that_finds_nothing_or_fails_says_so()
    {
        var commands = new PrinterPageTabsTests.FakeCommands
        {
            Discover = _ => Task.FromResult<IReadOnlyList<DiscoveredPrinter>>([]),
        };
        var dialog = Dialog(commands, Bambu);

        await dialog.DiscoverPrintersCommand.ExecuteAsync(null);
        Assert.False(dialog.HasDiscoveredPrinters);
        Assert.StartsWith("No printers found.", dialog.DiscoveryMessage);

        commands.Discover = _ => throw new ValidationException("agentId", "Choose the agent that looks for printers.");
        await dialog.DiscoverPrintersCommand.ExecuteAsync(null);
        Assert.Equal("Choose the agent that looks for printers.", dialog.DiscoveryMessage);
        Assert.False(dialog.IsDiscovering);
    }

    [Fact]
    public async Task A_found_printer_that_is_already_saved_says_so_unless_it_is_the_one_being_edited()
    {
        var p2s = new PrinterListItem(
            Guid.NewGuid(), "P2S-1", "acme.bambu", "Bambu Lab (LAN mode)", "192.168.1.140",
            new Dictionary<string, string> { ["url"] = "192.168.1.140", ["serialNumber"] = "22E8BJ620700748" }, [], true, 1);
        var klipperAtSameAddress = new PrinterListItem(
            Guid.NewGuid(), "Voron", "acme.klipper", "Klipper", "192.168.1.115",
            new Dictionary<string, string> { ["url"] = "192.168.1.115" }, [], true, 1);
        var commands = new PrinterPageTabsTests.FakeCommands
        {
            Discover = _ => Task.FromResult<IReadOnlyList<DiscoveredPrinter>>(
            [
                Found("3DP-22E-748", "192.168.1.102", "22E8BJ620700748"),
                Found("H2d", "192.168.1.115", "0948DB5C0700060"),
            ]),
        };
        commands.ConnectorList.AddRange([Bambu, Klipper]);
        var adding = new EditPrinterViewModel(
            new PrinterViewModel(new Printer()), Guid.NewGuid(), commands, commands.Catalog(), existingPrinters: [p2s, klipperAtSameAddress]);
        var editing = new EditPrinterViewModel(
            new PrinterViewModel(new Printer { Id = p2s.Id, Name = p2s.Name, ConnectorId = "acme.bambu" }), Guid.NewGuid(), commands, commands.Catalog(),
            existingPrinters: [p2s, klipperAtSameAddress]);

        await adding.DiscoverPrintersCommand.ExecuteAsync(null);
        await editing.DiscoverPrintersCommand.ExecuteAsync(null);

        Assert.True(adding.HideAddedPrinters);
        Assert.True(adding.HasAddedPrinters);
        Assert.Equal(Expected, adding.DiscoveredPrinters.Select(p => p.Name).ToArray());

        adding.HideAddedPrinters = false;
        Assert.Equal(new[] { "Already added as P2S-1", null }, adding.DiscoveredPrinters.Select(p => p.AddedNote).ToArray());
        Assert.False(editing.HasAddedPrinters);
        Assert.Equal(2, editing.DiscoveredPrinters.Count);
    }

    [Fact]
    public async Task When_every_found_printer_is_hidden_or_filtered_out_the_dialog_says_why()
    {
        var saved = new PrinterListItem(
            Guid.NewGuid(), "P2S-1", "acme.bambu", "Bambu Lab (LAN mode)", "192.168.1.102",
            new Dictionary<string, string> { ["url"] = "192.168.1.102" }, [], true, 1);
        var commands = new PrinterPageTabsTests.FakeCommands
        {
            Discover = _ => Task.FromResult<IReadOnlyList<DiscoveredPrinter>>([Found("3DP-22E-748", "192.168.1.102", "22E8BJ620700748")]),
        };
        commands.ConnectorList.Add(Bambu);
        var dialog = new EditPrinterViewModel(
            new PrinterViewModel(new Printer()), Guid.NewGuid(), commands, commands.Catalog(), existingPrinters: [saved]);

        await dialog.DiscoverPrintersCommand.ExecuteAsync(null);
        Assert.False(dialog.HasDiscoveredPrinters);
        Assert.Equal("The printer found is already added.", dialog.DiscoveryMessage);

        dialog.HideAddedPrinters = false;
        Assert.True(dialog.HasDiscoveredPrinters);
        Assert.False(dialog.HasDiscoveryMessage);

        dialog.DiscoveryFilter = "H2D";
        Assert.False(dialog.HasDiscoveredPrinters);
        Assert.Equal("No printer found matches \u201cH2D\u201d.", dialog.DiscoveryMessage);
    }

    [Fact]
    public async Task Many_found_printers_can_be_filtered_by_name_model_or_address()
    {
        var found = Enumerable.Range(1, EditPrinterViewModel.FilterThreshold + 1)
            .Select(i => Found($"Farm {i:00}", $"10.0.0.{i}", $"SERIAL{i:00}"))
            .Append(new DiscoveredPrinter("acme.bambu", "Office", "10.0.1.5", "O1D", new Dictionary<string, string> { ["url"] = "10.0.1.5" }))
            .ToList();
        var dialog = Dialog(new PrinterPageTabsTests.FakeCommands { Discover = _ => Task.FromResult<IReadOnlyList<DiscoveredPrinter>>(found) }, Bambu);

        await dialog.DiscoverPrintersCommand.ExecuteAsync(null);
        Assert.True(dialog.CanFilterDiscoveredPrinters);

        dialog.DiscoveryFilter = "farm 0";
        Assert.Equal(9, dialog.DiscoveredPrinters.Count);
        dialog.DiscoveryFilter = "o1d";
        Assert.Equal(ExpectedR, dialog.DiscoveredPrinters.Select(p => p.Name).ToArray());
        dialog.DiscoveryFilter = "10.0.0.7";
        Assert.Equal(ExpectedArray, dialog.DiscoveredPrinters.Select(p => p.Name).ToArray());
    }

    [Fact]
    public async Task Listing_again_keeps_what_the_user_changed_after_choosing_a_printer()
    {
        var saved = new PrinterListItem(
            Guid.NewGuid(), "P2S-1", "acme.bambu", "Bambu Lab (LAN mode)", "192.168.1.101",
            new Dictionary<string, string> { ["url"] = "192.168.1.101", ["serialNumber"] = "22E8BJ620800191" }, [], true, 1);
        var commands = new PrinterPageTabsTests.FakeCommands
        {
            Discover = _ => Task.FromResult<IReadOnlyList<DiscoveredPrinter>>(
            [
                Found("H2d", "192.168.1.115", "0948DB5C0700060"),
                Found("3DP-22E-191", "192.168.1.101", "22E8BJ620800191"),
            ]),
        };
        commands.ConnectorList.Add(Bambu);
        var dialog = new EditPrinterViewModel(
            new PrinterViewModel(new Printer()), Guid.NewGuid(), commands, commands.Catalog(), existingPrinters: [saved]);
        // Like the ListBox: clearing its items clears its selection through the two-way binding.
        dialog.DiscoveredPrinters.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                dialog.SelectedDiscoveredPrinter = null;
            }
        };
        await dialog.DiscoverPrintersCommand.ExecuteAsync(null);
        dialog.SelectedDiscoveredPrinter = dialog.DiscoveredPrinters.Single();
        dialog.Item.Fields.Single(f => f.Key == "url").Value = "h2d.lan";

        dialog.HideAddedPrinters = false;

        Assert.Equal("h2d.lan", Field(dialog, "url"));
        Assert.Equal("H2d", dialog.SelectedDiscoveredPrinter?.Name);
    }

    [Fact]
    public async Task A_found_printer_is_told_apart_by_its_serial_number_not_by_the_address_it_has_now()
    {
        var saved = new PrinterListItem(
            Guid.NewGuid(), "P2S-1", "acme.bambu", "Bambu Lab (LAN mode)", "192.168.1.102",
            new Dictionary<string, string> { ["url"] = "192.168.1.102", ["serialNumber"] = "22E8BJ620700748" }, [], true, 1);
        var commands = new PrinterPageTabsTests.FakeCommands
        {
            Discover = _ => Task.FromResult<IReadOnlyList<DiscoveredPrinter>>(
            [
                Found("H2S", "192.168.1.102", "0938BJ632801010"),
                Found("3DP-22E-748", "192.168.1.140", "22E8BJ620700748"),
            ]),
        };
        commands.ConnectorList.Add(Bambu);
        var dialog = new EditPrinterViewModel(
            new PrinterViewModel(new Printer()), Guid.NewGuid(), commands, commands.Catalog(), existingPrinters: [saved])
        {
            HideAddedPrinters = false
        };

        await dialog.DiscoverPrintersCommand.ExecuteAsync(null);

        // The H2S took over P2S-1's old address; P2S-1 itself moved to a new one.
        Assert.Equal(new[] { null, "Already added as P2S-1" }, dialog.DiscoveredPrinters.Select(p => p.AddedNote).ToArray());
    }

    [Fact]
    public async Task A_new_search_clears_the_filter()
    {
        var found = Enumerable.Range(1, EditPrinterViewModel.FilterThreshold + 1)
            .Select(i => Found($"Farm {i:00}", $"10.0.0.{i}", $"SERIAL{i:00}"))
            .ToList();
        var commands = new PrinterPageTabsTests.FakeCommands { Discover = _ => Task.FromResult<IReadOnlyList<DiscoveredPrinter>>(found) };
        var dialog = Dialog(commands, Bambu);
        await dialog.DiscoverPrintersCommand.ExecuteAsync(null);
        dialog.DiscoveryFilter = "farm 01";

        commands.Discover = _ => Task.FromResult<IReadOnlyList<DiscoveredPrinter>>([Found("Office", "10.0.1.5", "S1")]);
        await dialog.DiscoverPrintersCommand.ExecuteAsync(null);

        Assert.Null(dialog.DiscoveryFilter);
        Assert.Equal("Office", Assert.Single(dialog.DiscoveredPrinters).Name);
    }

    [Fact]
    public async Task A_search_cancelled_by_something_other_than_the_dialog_is_reported_as_failed()
    {
        var commands = new PrinterPageTabsTests.FakeCommands { Discover = _ => throw new TaskCanceledException() };
        var dialog = Dialog(commands, Bambu);

        await dialog.DiscoverPrintersCommand.ExecuteAsync(null);

        Assert.Equal("Looking for printers failed. See the log for details.", dialog.DiscoveryMessage);
    }

    [Fact]
    public void Finding_printers_is_offered_only_when_a_connector_can_look_for_them()
    {
        Assert.False(Dialog(new PrinterPageTabsTests.FakeCommands(), Klipper).CanDiscoverPrinters);
        Assert.True(Dialog(new PrinterPageTabsTests.FakeCommands(), Klipper, Bambu).CanDiscoverPrinters);
    }
}
