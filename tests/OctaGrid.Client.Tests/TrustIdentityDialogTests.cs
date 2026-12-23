using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Permissions;

namespace OctaGrid.Client.Tests;

/// <summary>The printer's settings offer to trust a certificate that waits for the user.</summary>
[Collection(UiCollection.Name)]
public class TrustIdentityDialogTests
{
    private readonly PrinterPageTabsTests.FakeCommands _commands = new();
    private readonly Guid _printerId = Guid.NewGuid();

    private EditPrinterViewModel Dialog(params Permission[] granted)
    {
        var state = new ApplicationState(new InMemorySettingsStore())
        {
            SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = granted },
        };
        var printer = new Printer { Id = _printerId, Name = "My printer", ConnectorId = "acme.two" };
        return new EditPrinterViewModel(
            new PrinterViewModel(printer), Guid.NewGuid(), _commands, _commands.Catalog(), permissions: new WorkspacePermissions(state));
    }

    private void Report(string? identity) =>
        WeakReferenceMessenger.Default.Send(
            new PrinterTelemetryData(new PrinterTelemetry(_printerId)
            {
                State = UniversalPrinterState.Offline,
                Conditions = [new PrinterCondition("certificate.changed", PrinterSeverity.Error, "It changed") { IdentityToTrust = identity }],
            }),
            _printerId);

    [Fact]
    public async Task The_button_shows_while_a_certificate_waits()
    {
        await HeadlessUi.RunAsync(() =>
        {
            var dialog = Dialog(Permission.View, Permission.ManagePrinters);
            Assert.False(dialog.HasIdentityToTrust);
            Assert.False(dialog.TrustIdentityCommand.CanExecute(null));

            Report("AB12");
            Assert.True(dialog.TrustIdentityCommand.CanExecute(null));
            Assert.Equal("AB12", dialog.IdentityCondition!.IdentityToTrust);

            Report(null);
            Assert.False(dialog.HasIdentityToTrust);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Users_who_may_not_manage_printers_are_not_offered_it()
    {
        await HeadlessUi.RunAsync(() =>
        {
            var dialog = Dialog(Permission.View);
            Report("AB12");

            Assert.False(dialog.HasIdentityToTrust);
            return Task.CompletedTask;
        });
    }
}
