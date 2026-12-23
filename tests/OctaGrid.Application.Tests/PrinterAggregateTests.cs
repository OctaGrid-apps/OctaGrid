using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.Tests;

/// <summary>The printer aggregate and its secrets: the rules that used to live in the printers service.</summary>
public sealed class PrinterAggregateTests
{
    private static readonly Guid WorkspaceId = Guid.NewGuid();

    private static Printer NewPrinter(string connectorId = "octagrid.moonraker")
    {
        var printer = Printer.Create(WorkspaceId, "Voron", connectorId, new Dictionary<string, string> { ["url"] = "10.0.0.1" }, enabled: true);
        printer.StoreSecrets("encrypted");
        return printer;
    }

    private static Agent AgentIn(Guid workspaceId) => new() { Id = Guid.NewGuid(), Name = "Agent", WorkspaceId = workspaceId };

    [Fact]
    public void A_new_printer_has_its_id_before_it_is_saved_and_no_agent()
    {
        var printer = Printer.Create(WorkspaceId, "Voron", "octagrid.moonraker", new Dictionary<string, string>(), enabled: false);

        Assert.NotEqual(Guid.Empty, printer.Id);
        Assert.Null(printer.AgentId);
        Assert.Null(printer.Status!.State);
    }

    [Theory]
    [InlineData("light a b", "b a", "light b a")]
    // A swap of two neighbours does not tell which one was dragged; the one that was first counts as moved.
    [InlineData("a x y b", "b a", "x y b a")]
    [InlineData("a m1 b m2", "b a", "m1 b m2 a")]
    [InlineData("a b x c", "c a b", "c a b x")]
    [InlineData("a x b c", "b c a", "x b c a")]
    [InlineData("m1 a b m2 x c", "m1 c a b m2", "m1 c a b m2 x")]
    [InlineData("a light b", "new a b", "new a light b")]
    [InlineData("a light", "a new", "a light new")]
    [InlineData("light", "b a", "light b a")]
    public void An_order_moves_only_the_actions_that_changed_place_and_keeps_the_ones_it_does_not_list(string saved, string listed, string expected)
    {
        var printer = NewPrinter();
        printer.OrderActions(saved.Split(' '));

        printer.OrderActions(listed.Split(' '));
        Assert.Equal(expected.Split(' '), printer.ActionOrder);

        var stored = printer.ActionOrder;
        printer.OrderActions(listed.Split(' '));
        Assert.Same(stored, printer.ActionOrder);
    }

    [Fact]
    public void An_order_that_would_grow_too_long_takes_the_place_of_the_last_unlisted_actions_only()
    {
        var printer = NewPrinter();
        printer.OrderActions(["x", "a", "y"]);
        printer.SetActionHidden("y", true);
        string[] listed = ["a", .. Enumerable.Range(0, Printer.MaxActionOrder - 2).Select(i => $"macro:{i}")];

        printer.OrderActions(listed);

        Assert.Equal(["x", .. listed], printer.ActionOrder);
        Assert.Equal(["y"], printer.HiddenActionIds);
    }

    [Fact]
    public void Another_connector_drops_the_saved_secrets()
    {
        var printer = NewPrinter();

        printer.Reconfigure("Voron", "octagrid.bambu-mqtt", new Dictionary<string, string>(), enabled: true);

        Assert.Null(printer.ProtectedSecrets);
    }

    [Fact]
    public void The_same_connector_in_another_case_keeps_the_saved_secrets()
    {
        var printer = NewPrinter();

        printer.Reconfigure("Renamed", "OctaGrid.Moonraker", new Dictionary<string, string>(), enabled: false);

        Assert.Equal("encrypted", printer.ProtectedSecrets);
        Assert.Equal("Renamed", printer.Name);
        Assert.False(printer.Enabled);
    }

    [Fact]
    public void A_printer_is_assigned_only_to_an_agent_of_its_workspace()
    {
        var printer = NewPrinter();
        var own = AgentIn(WorkspaceId);

        Assert.Throws<ValidationException>(() => printer.AssignTo(AgentIn(Guid.NewGuid())));
        printer.AssignTo(own);

        Assert.Equal(own.Id, printer.AgentId);
    }

    [Fact]
    public void Enabling_reports_whether_anything_changed()
    {
        var printer = NewPrinter();

        Assert.False(printer.SetEnabled(true));
        Assert.True(printer.SetEnabled(false));
    }

    [Fact]
    public void Entered_secrets_replace_remove_or_keep_the_saved_ones()
    {
        var saved = new PrinterSecrets(new Dictionary<string, string> { ["apiKey"] = "old", ["password"] = "keep", ["token"] = "drop" });

        var result = saved.With(new Dictionary<string, string> { ["apiKey"] = "new", ["token"] = "", ["code"] = "added" });

        Assert.Equal(
            new Dictionary<string, string> { ["apiKey"] = "new", ["password"] = "keep", ["code"] = "added" },
            result.Values);
        Assert.Equal(["apiKey", "code", "password"], result.Keys);
    }

    [Fact]
    public void Empty_values_are_never_kept_as_secrets()
    {
        var secrets = new PrinterSecrets(new Dictionary<string, string> { ["apiKey"] = "" });

        Assert.True(secrets.IsEmpty);
        Assert.Same(PrinterSecrets.None, PrinterSecrets.None.With(null));
    }
}
