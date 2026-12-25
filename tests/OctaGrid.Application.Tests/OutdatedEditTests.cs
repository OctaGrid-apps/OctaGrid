using Microsoft.EntityFrameworkCore;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Tests;

/// <summary>A change that replaces everything saved is refused when someone else changed the printer since it was read.</summary>
public sealed class OutdatedEditTests : IDisposable
{
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly AgentLinkFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static Dictionary<string, string> Url(string url) => new() { ["url"] = url };

    [Fact]
    public async Task An_edit_of_an_outdated_printer_changes_nothing()
    {
        var opened = await _fixture.CreatePrinter();
        await using (var context = _fixture.NewContext())
        {
            await _fixture.Printers(context).Update(
                _fixture.UserId,
                opened.Id,
                new UpdatePrinterRequest("Printer", "octagrid.moonraker", Url("10.0.0.7"), new Dictionary<string, string> { ["apiKey"] = "newer" }, opened.Version),
                None);
        }

        await using (var context = _fixture.NewContext())
        {
            await Assert.ThrowsAsync<ConflictException>(() => _fixture.Printers(context).Update(
                _fixture.UserId,
                opened.Id,
                new UpdatePrinterRequest("Renamed", opened.ConnectorId, opened.Settings, null, opened.Version),
                None));
        }

        await using var check = _fixture.NewContext();
        var saved = await _fixture.Printers(check).GetPrinter(_fixture.UserId, _fixture.WorkspaceId, opened.Id, None);
        Assert.Equal(("Printer", "octagrid.moonraker", "10.0.0.7"), (saved.Name, saved.ConnectorId, saved.Settings["url"]));
        var secrets = await _fixture.Secrets(check).ReadSavedAsync(opened.Id, saved.ConnectorId, None);
        Assert.Equal("newer", secrets.Values["apiKey"]);
    }

    [Fact]
    public async Task A_status_saved_while_a_printer_is_edited_does_not_refuse_the_edit()
    {
        var opened = await _fixture.CreatePrinter();
        await using (var context = _fixture.NewContext())
        {
            var printer = await context.Printers.SingleAsync(p => p.Id == opened.Id, None);
            Assert.True(printer.ObserveState(UniversalPrinterState.Printing, DateTimeOffset.UtcNow));
            await context.SaveChangesAsync(None);
        }

        await using var edit = _fixture.NewContext();
        var updated = await _fixture.Printers(edit).Update(
            _fixture.UserId, opened.Id, new UpdatePrinterRequest("Renamed", opened.ConnectorId, opened.Settings, null, opened.Version), None);

        Assert.Equal(("Renamed", UniversalPrinterState.Printing), (updated.Name, updated.State));
    }

    [Fact]
    public async Task Of_two_users_who_pin_at_the_same_time_the_second_is_refused_and_no_pin_is_lost()
    {
        var printer = await _fixture.CreatePrinter();
        var first = await Pinned(printer.Id);
        var second = await Pinned(printer.Id);

        await Pin(printer.Id, first with { Pinned = ["home"] });
        await Assert.ThrowsAsync<ConflictException>(() => Pin(printer.Id, second with { Pinned = ["light"] }));
        Assert.Equal(["home"], (await Pinned(printer.Id)).Pinned);

        var again = await Pinned(printer.Id);
        await Pin(printer.Id, again with { Pinned = [.. again.Pinned, "light"] });
        Assert.Equal(["home", "light"], (await Pinned(printer.Id)).Pinned);
    }

    private async Task<PrinterActionPins> Pinned(Guid printerId)
    {
        await using var context = _fixture.NewContext();
        return (await _fixture.ActionSettings(context).Preferences(_fixture.UserId, printerId, None)).Pins;
    }

    private async Task Pin(Guid printerId, PrinterActionPins pins)
    {
        await using var context = _fixture.NewContext();
        await _fixture.ActionSettings(context).SetPinned(_fixture.UserId, printerId, pins, None);
    }
}
