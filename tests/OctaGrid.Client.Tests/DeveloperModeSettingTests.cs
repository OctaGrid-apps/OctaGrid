using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Tests;

/// <summary>The Developer mode setting: off until the user agrees, and turning it off takes its tools with it.</summary>
[Collection(UiCollection.Name)]
public class DeveloperModeSettingTests
{
    [Fact]
    public async Task Turning_developer_mode_on_is_not_saved_unless_the_user_agrees()
    {
        // The settings are not in a window here, so the question cannot be shown, which counts as "no".
        await HeadlessUi.Run(async () =>
        {
            var store = new InMemorySettingsStore();
            var viewModel = new SettingsViewModel(store, new ApplicationState(store), new NullUpdateService());
            await viewModel.LoadDataCommand.ExecuteAsync(null);

            viewModel.IsDeveloperMode = true;

            Assert.False(viewModel.ShowDebugLogging);
            Assert.False(store.ClientSettings.IsDeveloperMode);
            Assert.False(viewModel.IsDeveloperMode);
        });
    }

    [Fact]
    public async Task Turning_developer_mode_off_ends_debug_logging_and_unloads_the_developer_folder()
    {
        var store = new InMemorySettingsStore(new ClientSettings
        {
            IsDeveloperMode = true,
            IsDebugLogging = true,
            DeveloperExtensionsFolder = "C:/dev",
            DeveloperExtensionsAgentId = DesignOctaGridClient.DesignAgentId,
        });
        var extensions = new DesignExtensionsClient();
        await extensions.SetDeveloperFolderAsync(DesignOctaGridClient.DesignAgentId, "C:/dev", CancellationToken.None);
        var agents = new DesignOctaGridClient();
        var viewModel = new SettingsViewModel(store, new ApplicationState(store), new NullUpdateService(),
            extensionsClient: extensions, agentDirectory: new AgentDirectory(agents, agents));
        await viewModel.LoadDataCommand.ExecuteAsync(null);

        Assert.True(viewModel.ShowDebugLogging);

        viewModel.IsDeveloperMode = false;
        await viewModel.UnloadDeveloperExtensionsCommand.ExecutionTask!;

        Assert.False(viewModel.ShowDebugLogging);
        Assert.False(viewModel.IsDebugLogging);
        Assert.False(store.ClientSettings.IsDeveloperMode);
        Assert.False(store.ClientSettings.IsDebugLogging);
        Assert.Null(store.ClientSettings.DeveloperExtensionsFolder);
        Assert.Null(await extensions.GetDeveloperFolderAsync(DesignOctaGridClient.DesignAgentId, CancellationToken.None));
    }
}
