using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Controls;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Client.Tests;

[Collection(UiCollection.Name)]
public class PrinterExtrusionViewModelTests
{
    private readonly PrinterPageTabsTests.FakeCommands _commands = new();

    private PrinterExtrusionViewModel Create(double? current = 250, double? target = 250, int? min = 170) =>
        new(Guid.NewGuid(), true, _commands, NullLogger<PrinterExtrusionViewModel>.Instance)
        {
            State = UniversalPrinterState.Idle,
            Nozzle = new MainTemperature(Nozzle(current, target, min), "Hotend T1", IsActive: true),
        };

    private static TemperatureSensor Nozzle(double? current = 250, double? target = 250, int? min = 170, string id = "nozzle") =>
        new(id, TemperatureRole.Nozzle, current) { Target = target, MinExtrudeTemperature = min };

    [Fact]
    public async Task Extrude_and_retract_name_the_nozzle_shown()
    {
        var extrusion = Create();
        Assert.Equal("Hotend T1 · 10 mm", extrusion.Title);
        Assert.Null(extrusion.Note);

        await extrusion.ExtrudeCommand.ExecuteAsync(null);
        await extrusion.RetractCommand.ExecuteAsync(null);

        Assert.Equal([("nozzle", 10), ("nozzle", -10)], _commands.Extrusions);
    }

    [Theory]
    [InlineData(20.0, 0.0, 170, "Heat the nozzle to at least 170 °C first.")]
    [InlineData(169.0, 0.0, 170, "Heat the nozzle to at least 170 °C first.")]
    [InlineData(180.0, 250.0, 170, "Still heating (180 of 250 °C).")]
    [InlineData(null, 250.0, 170, "The nozzle's temperature is not known.")]
    [InlineData(250.0, 250.0, null, "This nozzle cannot extrude right now.")]
    public void A_nozzle_that_is_not_ready_says_why(double? current, double? target, int? min, string note)
    {
        var extrusion = Create(current, target, min);

        Assert.Equal(note, extrusion.Note);
        Assert.False(extrusion.ExtrudeCommand.CanExecute(null));
        Assert.False(extrusion.RetractCommand.CanExecute(null));
    }

    [Fact]
    public void The_buttons_are_off_while_printing_changing_filament_or_without_one_active_nozzle()
    {
        var extrusion = Create();

        extrusion.State = UniversalPrinterState.Printing;
        Assert.Equal("Pause the print first.", extrusion.Note);
        Assert.False(extrusion.ExtrudeCommand.CanExecute(null));

        extrusion.State = UniversalPrinterState.Paused;
        Assert.True(extrusion.ExtrudeCommand.CanExecute(null));

        extrusion.IsChangingFilament = true;
        Assert.False(extrusion.ExtrudeCommand.CanExecute(null));
        extrusion.IsChangingFilament = false;

        extrusion.Nozzle = null;
        Assert.Equal("No single nozzle is active.", extrusion.Note);
        Assert.False(extrusion.ExtrudeCommand.CanExecute(null));
        Assert.True(extrusion.IsAvailable);
    }

    [Theory]
    [InlineData(UniversalPrinterState.Preparing, "The printer is preparing a print.")]
    [InlineData(UniversalPrinterState.Error, "The printer reports an error.")]
    [InlineData(UniversalPrinterState.Offline, "The printer is not connected.")]
    [InlineData(UniversalPrinterState.Connecting, "The printer is not connected.")]
    public void A_state_that_allows_no_extrusion_says_why(UniversalPrinterState state, string note)
    {
        var extrusion = Create();

        extrusion.State = state;

        Assert.Equal(note, extrusion.Note);
        Assert.False(extrusion.ExtrudeCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_buttons_are_off_until_the_printer_answers()
    {
        var answer = new TaskCompletionSource();
        _commands.ExtrusionAnswer = answer.Task;
        var extrusion = Create();

        var running = extrusion.ExtrudeCommand.ExecuteAsync(null);
        Assert.Equal("Waiting for the printer to answer.", extrusion.Note);
        Assert.False(extrusion.RetractCommand.CanExecute(null));

        answer.SetResult();
        await running;
        Assert.True(extrusion.RetractCommand.CanExecute(null));
    }

    [Fact]
    public void The_page_passes_on_the_state_a_filament_change_and_the_active_nozzle()
    {
        var (page, _, item) = PrinterPageTabsTests.Create(ConnectorCapabilities.Extrusion);

        Send(active: 0, changing: true);
        Assert.Equal((UniversalPrinterState.Paused, true, "a"), (page.Extrusion.State, page.Extrusion.IsChangingFilament, page.Extrusion.Nozzle?.Sensor.Id));

        Send(active: 1, changing: false);
        Assert.Equal((false, "b"), (page.Extrusion.IsChangingFilament, page.Extrusion.Nozzle?.Sensor.Id));

        void Send(int active, bool changing) => WeakReferenceMessenger.Default.Send(
            new PrinterTelemetryData(new PrinterTelemetry(item.Id)
            {
                State = UniversalPrinterState.Paused,
                IsChangingFilament = changing,
                Tools = [new PrinterTool("t0", 0) { IsActive = active == 0 }, new PrinterTool("t1", 1) { IsActive = active == 1 }],
                Temperatures = [Nozzle(id: "a") with { ToolId = "t0" }, Nozzle(id: "b") with { ToolId = "t1" }],
            }),
            item.Id);
    }

    [Theory]
    [InlineData(true, true, 170, true)]
    [InlineData(false, true, 170, false)]
    [InlineData(true, false, 170, false)]
    [InlineData(true, true, null, false)]
    public async Task The_buttons_show_only_with_the_capability_the_permission_and_a_nozzle_that_can(
        bool capability, bool permitted, int? min, bool shown)
    {
        await HeadlessUi.Run(() =>
        {
            IReadOnlyList<Permission> granted = permitted ? [Permission.View, Permission.ControlPrint] : [Permission.View];
            var permissions = new WorkspacePermissions(new ApplicationState(new InMemorySettingsStore())
            {
                SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = granted },
            });
            var (page, _, item) = PrinterPageTabsTests.Create(
                capability ? ConnectorCapabilities.Extrusion : ConnectorCapabilities.None, permissions: permissions);
            WeakReferenceMessenger.Default.Send(
                new PrinterTelemetryData(new PrinterTelemetry(item.Id) { State = UniversalPrinterState.Idle, Temperatures = [Nozzle(min: min)] }), item.Id);
            var view = new PrinterPageView { DataContext = page };
            var window = new Window { Content = view, Width = 1100, Height = 900 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            // The panel may not exist in the visual tree while its card is hidden.
            Assert.Equal(shown, view.GetVisualDescendants().OfType<PrinterExtrusionPanel>().Any(p => p.IsEffectivelyVisible));
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<PrinterMotionPanel>(), p => p.IsEffectivelyVisible);
            window.Close();
        });
    }
}
