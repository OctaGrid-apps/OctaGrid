using Avalonia.Controls;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Tests;

/// <summary>What closing the main window does, and the Close to the system tray setting.</summary>
public class CloseToTrayTests
{
    [Theory]
    [InlineData(true, false, WindowCloseReason.WindowClosing, MainWindowCloseAction.HideToTray)]
    [InlineData(false, false, WindowCloseReason.WindowClosing, MainWindowCloseAction.ExitFirst)]
    [InlineData(true, true, WindowCloseReason.WindowClosing, MainWindowCloseAction.ExitFirst)]
    [InlineData(true, false, WindowCloseReason.ApplicationShutdown, MainWindowCloseAction.ExitFirst)]
    public void A_user_close_hides_to_the_tray_only_with_the_setting_on(
        bool closeToTray, bool exitRequested, WindowCloseReason reason, MainWindowCloseAction expected)
    {
        Assert.Equal(expected, MainWindowClosing.Decide(closeToTray, exitRequested, stopped: false, sessionEnding: false, reason));
    }

    [Theory]
    [InlineData(false, true, WindowCloseReason.ApplicationShutdown)]
    [InlineData(false, true, WindowCloseReason.WindowClosing)]
    [InlineData(false, false, WindowCloseReason.OSShutdown)]
    [InlineData(true, false, WindowCloseReason.ApplicationShutdown)]
    public void The_window_closes_at_once_when_Windows_ends_the_session_or_the_runtimes_have_stopped(
        bool stopped, bool sessionEnding, WindowCloseReason reason)
    {
        Assert.Equal(MainWindowCloseAction.Close, MainWindowClosing.Decide(closeToTray: true, exitRequested: false, stopped, sessionEnding, reason));
    }

    [Fact]
    public void Close_to_tray_is_on_by_default()
    {
        Assert.True(new ClientSettings().CloseToTray);
    }

    [Fact]
    public async Task Turning_it_back_while_the_first_change_is_saving_ends_saved_as_the_switch_shows()
    {
        var store = new HeldSettingsStore(new ClientSettings { CloseToTray = true, Mode = ClientMode.Local });
        var viewModel = new SettingsViewModel(store, new ApplicationState(store), new NullUpdateService());
        await viewModel.LoadDataCommand.ExecuteAsync(null);

        viewModel.CloseToTray = false;
        viewModel.CloseToTray = true;
        (await store.NextSaveAsync()).SetResult();
        (await store.NextSaveAsync()).SetResult();
        await store.Idle();

        Assert.True(viewModel.CloseToTray);
        Assert.True(store.ClientSettings.CloseToTray);
    }

    [Fact]
    public async Task The_switch_shows_the_saved_setting_and_saves_a_change_at_once()
    {
        var store = new InMemorySettingsStore(new ClientSettings { CloseToTray = false });
        var viewModel = new SettingsViewModel(store, new ApplicationState(store), new NullUpdateService());

        await viewModel.LoadDataCommand.ExecuteAsync(null);
        Assert.False(viewModel.CloseToTray);

        viewModel.CloseToTray = true;

        Assert.True(store.ClientSettings.CloseToTray);
    }
}
