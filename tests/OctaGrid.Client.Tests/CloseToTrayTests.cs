using Avalonia.Controls;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Tests;

/// <summary>Closing the main window hides it to the tray only when the user closes it and the setting is on.</summary>
public class CloseToTrayTests
{
    // The main window draws its own caption buttons, and their X closes the window programmatically, so a
    // programmatic close is a user's close too.
    [Theory]
    [InlineData(true, false, WindowCloseReason.WindowClosing, true)]
    [InlineData(false, false, WindowCloseReason.WindowClosing, false)]
    [InlineData(true, true, WindowCloseReason.WindowClosing, false)]
    [InlineData(true, false, WindowCloseReason.ApplicationShutdown, false)]
    [InlineData(true, false, WindowCloseReason.OSShutdown, false)]
    public void HidesToTray_only_for_a_user_close_with_the_setting_on(
        bool closeToTray, bool exitRequested, WindowCloseReason reason, bool hides)
    {
        Assert.Equal(hides, MainWindowClosing.HidesToTray(closeToTray, exitRequested, reason));
    }

    [Fact]
    public void Close_to_tray_is_on_by_default()
    {
        Assert.True(new ClientSettings().CloseToTray);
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
