using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Protocol.Workspaces;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Permissions;

namespace OctaGrid.Client.Tests;

[Collection(UiCollection.Name)]
public class PrinterTemperatureViewModelTests
{
    private readonly PrinterPageTabsTests.FakeCommands _commands = new();
    private readonly PrinterPageTabsTests.RecordingNotifications _notifications = new();

    private PrinterTemperatureViewModel Create(UniversalPrinterState state = UniversalPrinterState.Idle) =>
        new(Guid.NewGuid(), true, _commands, NullLogger<PrinterTemperatureViewModel>.Instance, _notifications) { State = state };

    private static TemperatureTileViewModel Tile(double? target = null, int? max = 300, string id = "nozzle")
    {
        var tile = new TemperatureTileViewModel(id, "Hotend");
        tile.Show(new MainTemperature(new TemperatureSensor(id, TemperatureRole.Nozzle, 20) { Target = target, MaxTarget = max }, "Hotend", false));
        return tile;
    }

    [Theory]
    [InlineData(210.0, "210")]
    [InlineData(0.0, "")]
    [InlineData(null, "")]
    public void Editing_starts_from_the_current_target(double? target, string input)
    {
        var temperature = Create();

        temperature.Edit(Tile(target));

        Assert.Equal(input, temperature.Input);
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("300", true)]
    [InlineData("301", false)]
    [InlineData("-1", false)]
    [InlineData("+5", false)]
    [InlineData("60.5", false)]
    [InlineData("abc", false)]
    [InlineData("", false)]
    public void Only_whole_degrees_up_to_the_heaters_limit_can_be_set(string input, bool allowed)
    {
        var temperature = Create();
        temperature.Edit(Tile());

        temperature.Input = input;

        Assert.Equal(allowed, temperature.SetCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(UniversalPrinterState.Idle, false, true, true)]
    [InlineData(UniversalPrinterState.Paused, false, true, true)]
    [InlineData(UniversalPrinterState.Printing, false, true, false)]
    [InlineData(UniversalPrinterState.Preparing, false, false, false)]
    [InlineData(UniversalPrinterState.Offline, false, false, false)]
    [InlineData(UniversalPrinterState.Idle, true, false, false)]
    public void The_buttons_follow_the_printers_state(UniversalPrinterState state, bool changing, bool set, bool turnOff)
    {
        var temperature = Create(state);
        temperature.IsChangingFilament = changing;
        temperature.Edit(Tile());

        temperature.Input = "60";

        Assert.Equal(set, temperature.SetCommand.CanExecute(null));
        Assert.Equal(turnOff, temperature.TurnOffCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_taken_target_is_announced_and_turning_off_sends_zero()
    {
        var temperature = Create();
        var accepted = 0;
        temperature.Accepted += (_, _) => accepted++;
        temperature.Edit(Tile());
        temperature.Input = "215";

        await temperature.SetCommand.ExecuteAsync(null);
        await temperature.TurnOffCommand.ExecuteAsync(null);

        Assert.Equal([("nozzle", 215), ("nozzle", 0)], _commands.TemperaturesSet);
        Assert.Equal(2, accepted);
        Assert.Null(temperature.Error);
    }

    [Fact]
    public async Task Both_buttons_are_off_while_busy_and_another_heaters_flyout_is_not_closed()
    {
        var answer = new TaskCompletionSource();
        _commands.TemperatureAnswer = answer.Task;
        var temperature = Create();
        var accepted = 0;
        temperature.Accepted += (_, _) => accepted++;
        temperature.Edit(Tile());
        temperature.Input = "215";

        var running = temperature.SetCommand.ExecuteAsync(null);
        Assert.False(temperature.SetCommand.CanExecute(null));
        Assert.False(temperature.TurnOffCommand.CanExecute(null));

        temperature.Edit(Tile(id: "bed"));
        Assert.Equal("Waiting for the printer to answer.", temperature.Note);
        answer.SetResult();
        await running;

        Assert.Equal(0, accepted);
        Assert.Null(temperature.Note);
        Assert.True(temperature.TurnOffCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_answer_from_before_the_flyout_was_reopened_leaves_the_new_edit_alone(bool fails)
    {
        var answer = new TaskCompletionSource();
        _commands.TemperatureAnswer = answer.Task;
        var temperature = Create();
        var accepted = 0;
        temperature.Accepted += (_, _) => accepted++;
        var tile = Tile();
        temperature.Edit(tile);
        temperature.Input = "215";
        var running = temperature.SetCommand.ExecuteAsync(null);

        temperature.Close();
        temperature.Edit(tile);
        temperature.Input = "180";
        if (fails)
        {
            answer.SetException(new ValidationException("celsius", "The printer refused."));
        }
        else
        {
            answer.SetResult();
        }

        await running;

        Assert.Equal(0, accepted);
        Assert.Null(temperature.Error);
        Assert.Equal("180", temperature.Input);
    }

    [Fact]
    public void A_changed_limit_reaches_the_open_flyout()
    {
        var temperature = Create();
        var tile = Tile();
        temperature.Edit(tile);
        temperature.Input = "200";
        var checks = 0;
        var ranges = 0;
        temperature.SetCommand.CanExecuteChanged += (_, _) => checks++;
        temperature.PropertyChanged += (_, e) => ranges += e.PropertyName == nameof(temperature.Range) ? 1 : 0;

        Limit(180);
        Assert.False(temperature.SetCommand.CanExecute(null));
        Assert.Equal((1, 1), (checks, ranges));

        Limit(300);
        Assert.True(temperature.SetCommand.CanExecute(null));
        Assert.Equal((2, 2), (checks, ranges));

        void Limit(int max) => tile.Show(new MainTemperature(
            new TemperatureSensor(tile.SensorId, TemperatureRole.Nozzle, 20) { Target = 0, MaxTarget = max }, tile.Label, IsActive: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failure_shows_in_the_flyout_or_as_a_notification_once_it_is_closed(bool closed)
    {
        var answer = new TaskCompletionSource();
        _commands.TemperatureAnswer = answer.Task;
        var temperature = Create();
        temperature.Edit(Tile());
        temperature.Input = "215";

        var running = temperature.SetCommand.ExecuteAsync(null);
        if (closed)
        {
            temperature.Close();
        }

        answer.SetException(new ValidationException("celsius", "The printer refused."));
        await running;

        if (closed)
        {
            Assert.Null(temperature.Error);
            Assert.Contains("The printer refused.", Assert.Single(_notifications.Errors).Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("The printer refused.", temperature.Error!, StringComparison.Ordinal);
            Assert.Equal("215", temperature.Input);
            Assert.Empty(_notifications.Errors);
        }
    }

    [Fact]
    public async Task A_target_the_printer_did_not_confirm_is_not_called_unset_once_the_flyout_is_closed()
    {
        var answer = new TaskCompletionSource();
        _commands.TemperatureAnswer = answer.Task;
        var temperature = Create();
        temperature.Edit(Tile());
        temperature.Input = "215";
        var running = temperature.SetCommand.ExecuteAsync(null);
        temperature.Close();

        answer.SetException(new UnconfirmedCommandException("Check the printer."));
        await running;

        Assert.Equal([("Hotend temperature was not confirmed", "Check the printer.")], _notifications.Warnings);
        Assert.Empty(_notifications.Errors);
    }

    [Fact]
    public void The_page_passes_on_the_printers_state_and_a_filament_change()
    {
        var (page, _, item) = PrinterPageTabsTests.Create(ConnectorCapabilities.TemperatureControl);

        Send(UniversalPrinterState.Printing, changing: true);
        Assert.Equal((UniversalPrinterState.Printing, true), (page.Temperature.State, page.Temperature.IsChangingFilament));

        Send(UniversalPrinterState.Paused, changing: false);
        Assert.Equal((UniversalPrinterState.Paused, false), (page.Temperature.State, page.Temperature.IsChangingFilament));

        void Send(UniversalPrinterState state, bool changing) => WeakReferenceMessenger.Default.Send(
            new PrinterTelemetryData(new PrinterTelemetry(item.Id) { State = state, IsChangingFilament = changing }), item.Id);
    }

    [Theory]
    [InlineData(true, true, 300, true)]
    [InlineData(false, true, 300, false)]
    [InlineData(true, false, 300, false)]
    [InlineData(true, true, null, false)]
    public async Task The_tile_offers_setting_only_with_the_capability_the_permission_and_a_limit(
        bool capability, bool permitted, int? max, bool offered)
    {
        await HeadlessUi.Run(() =>
        {
            IReadOnlyList<Permission> granted = permitted ? [Permission.View, Permission.ControlPrint] : [Permission.View];
            var permissions = new WorkspacePermissions(new ApplicationState(new InMemorySettingsStore())
            {
                SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = granted },
            });
            var (page, _, item) = PrinterPageTabsTests.Create(
                capability ? ConnectorCapabilities.TemperatureControl : ConnectorCapabilities.None, permissions: permissions);
            WeakReferenceMessenger.Default.Send(
                new PrinterTelemetryData(new PrinterTelemetry(item.Id)
                {
                    State = UniversalPrinterState.Idle,
                    Temperatures = [new TemperatureSensor(TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, 20) { MaxTarget = max }],
                }),
                item.Id);
            var view = new PrinterPageView { DataContext = page };
            var window = new Window { Content = view, Width = 1100, Height = 900 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var label = Assert.Single(item.Temperatures).SetLabel;
            var button = view.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == label);

            Assert.Equal(offered, button.IsVisible);
            window.Close();
        });
    }
}
