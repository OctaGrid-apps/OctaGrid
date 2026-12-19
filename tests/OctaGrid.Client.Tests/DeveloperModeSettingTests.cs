using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using OctaGrid.Client.Controls.Dialogs;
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

    [Fact]
    public async Task Turning_developer_mode_off_leaves_the_agents_alone_when_it_was_turned_on_again_while_saving()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var store = new HeldSettingsStore(new ClientSettings
            {
                Mode = ClientMode.Local,
                IsDeveloperMode = true,
                DeveloperExtensionsFolder = "C:/dev",
                DeveloperExtensionsAgentId = DesignOctaGridClient.DesignAgentId,
            });
            var extensions = new DesignExtensionsClient();
            await extensions.SetDeveloperFolderAsync(DesignOctaGridClient.DesignAgentId, "C:/dev", CancellationToken.None);
            var agents = new DesignOctaGridClient();
            var viewModel = new SettingsViewModel(store, new ApplicationState(store), new NullUpdateService(),
                extensionsClient: extensions, agentDirectory: new AgentDirectory(agents, agents));
            var window = new Window();
            window.SetValue(DialogManager.RegisterProperty, viewModel);
            window.Show();
            await viewModel.LoadDataCommand.ExecuteAsync(null);

            viewModel.IsDeveloperMode = false;
            var turnOff = await store.NextSaveAsync();
            viewModel.IsDeveloperMode = true;
            Answer(window, true);
            turnOff.SetResult();
            (await store.NextSaveAsync()).SetResult();
            await store.Idle();
            Dispatcher.UIThread.RunJobs();

            Assert.True(store.ClientSettings.IsDeveloperMode);
            Assert.Equal("C:/dev", await extensions.GetDeveloperFolderAsync(DesignOctaGridClient.DesignAgentId, CancellationToken.None));
            window.Close();
        });
    }

    [Fact]
    public async Task An_earlier_save_that_fails_while_the_question_is_open_leaves_the_switch_to_the_answer()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var store = new HeldSettingsStore(new ClientSettings { Mode = ClientMode.Local });
            var viewModel = new SettingsViewModel(store, new ApplicationState(store), new NullUpdateService());
            var window = new Window();
            window.SetValue(DialogManager.RegisterProperty, viewModel);
            window.Show();

            viewModel.IsDeveloperMode = true;
            Answer(window, true);
            var firstSave = await store.NextSaveAsync();

            viewModel.IsDeveloperMode = false;
            viewModel.IsDeveloperMode = true;
            firstSave.SetException(new IOException("Disk full."));
            await store.Idle();
            Dispatcher.UIThread.RunJobs();
            Assert.True(viewModel.IsDeveloperMode);

            Answer(window, true);
            var secondSave = await store.NextSaveAsync();
            Assert.True(store.ClientSettings.IsDeveloperMode);
            Assert.True(viewModel.IsDeveloperMode);
            secondSave.SetResult();
            await store.Idle();
            Dispatcher.UIThread.RunJobs();

            Assert.True(store.ClientSettings.IsDeveloperMode);
            Assert.True(viewModel.IsDeveloperMode);
            window.Close();
        });

    }

    // Answers the question that is open: there is one at a time.
    private static void Answer(Window window, bool agreed) =>
        OverlayLayer.GetOverlayLayer(window)!.Children.OfType<OverlayDialog>().Single().Close(agreed);
}
