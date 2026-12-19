using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Tests;

/// <summary>The Launch at startup setting: saved and passed to Windows at once, and Windows' own choice explained.</summary>
public class LaunchAtStartupTests
{
    private sealed class FakeStartupLaunch : IStartupLaunch
    {
        public bool IsSupported { get; init; } = true;

        public StartupLaunchState? Answer { get; init; }

        public List<bool> Requests { get; } = [];

        public Task<StartupLaunchState> ApplyAsync(bool enabled, CancellationToken cancellationToken)
        {
            Requests.Add(enabled);
            return Task.FromResult(Answer ?? (enabled ? StartupLaunchState.Enabled : StartupLaunchState.Disabled));
        }
    }

    private static (SettingsViewModel ViewModel, InMemorySettingsStore Store) Create(FakeStartupLaunch launch, bool launchAtStartup = true)
    {
        var store = new InMemorySettingsStore(new ClientSettings { LaunchAtStartup = launchAtStartup });
        var viewModel = new SettingsViewModel(store, new ApplicationState(store), new NullUpdateService(), startupLaunch: launch);
        return (viewModel, store);
    }

    [Fact]
    public void Launch_at_startup_is_on_by_default()
    {
        Assert.True(new ClientSettings().LaunchAtStartup);
    }

    [Fact]
    public async Task Turning_it_off_is_saved_and_passed_to_Windows()
    {
        var launch = new FakeStartupLaunch();
        var (viewModel, store) = Create(launch);
        await viewModel.LoadDataCommand.ExecuteAsync(null);

        viewModel.LaunchAtStartup = false;

        Assert.False(store.ClientSettings.LaunchAtStartup);
        Assert.Equal([true, false], launch.Requests);
        Assert.Null(viewModel.LaunchAtStartupNote);
    }

    [Fact]
    public async Task A_change_that_could_not_be_saved_is_not_passed_to_Windows_and_the_switch_goes_back()
    {
        var launch = new FakeStartupLaunch();
        var store = new HeldSettingsStore(new ClientSettings { LaunchAtStartup = true, Mode = ClientMode.Local });
        var viewModel = new SettingsViewModel(store, new ApplicationState(store), new NullUpdateService(), startupLaunch: launch);
        await viewModel.LoadDataCommand.ExecuteAsync(null);

        var switchedBack = new TaskCompletionSource();
        viewModel.LaunchAtStartup = false;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.LaunchAtStartup) && viewModel.LaunchAtStartup)
            {
                switchedBack.TrySetResult();
            }
        };
        (await store.NextSaveAsync()).SetException(new IOException("Disk full."));
        await switchedBack.Task.WaitAsync(TestContext.Current.CancellationToken);

        Assert.True(viewModel.LaunchAtStartup);
        Assert.True(store.ClientSettings.LaunchAtStartup);
        Assert.Equal([true], launch.Requests);
    }

    [Fact]
    public async Task A_start_the_user_turned_off_in_Windows_is_explained_and_the_setting_is_kept()
    {
        var launch = new FakeStartupLaunch { Answer = StartupLaunchState.DisabledByUser };
        var (viewModel, store) = Create(launch);

        await viewModel.LoadDataCommand.ExecuteAsync(null);

        Assert.True(viewModel.LaunchAtStartup);
        Assert.True(store.ClientSettings.LaunchAtStartup);
        Assert.Contains("Windows Settings > Apps > Startup", viewModel.LaunchAtStartupNote);
    }

    [Theory]
    [InlineData(true, StartupLaunchState.Enabled, false)]
    [InlineData(true, StartupLaunchState.DisabledByUser, true)]
    [InlineData(true, StartupLaunchState.DisabledByPolicy, true)]
    [InlineData(false, StartupLaunchState.Disabled, false)]
    [InlineData(false, StartupLaunchState.DisabledByUser, false)]
    [InlineData(false, StartupLaunchState.EnabledByPolicy, true)]
    public void A_note_is_shown_only_when_Windows_does_not_do_what_the_switch_says(bool enabled, StartupLaunchState state, bool noted)
    {
        Assert.Equal(noted, SettingsViewModel.StartupLaunchNote(enabled, state) is not null);
    }

    [Fact]
    public async Task An_install_that_cannot_start_at_sign_in_hides_the_switch_and_asks_Windows_nothing()
    {
        var launch = new FakeStartupLaunch { IsSupported = false };
        var (viewModel, _) = Create(launch);

        await viewModel.LoadDataCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsLaunchAtStartupSupported);
        Assert.Empty(launch.Requests);
    }

    [Theory]
    [InlineData(new[] { "--background" }, true)]
    [InlineData(new[] { "--extensions-dev", "C:/x", "--BACKGROUND" }, true)]
    [InlineData(new[] { "--extensions-dev", "C:/x" }, false)]
    [InlineData(new string[0], false)]
    public void A_start_at_sign_in_is_recognised_by_its_argument(string[] args, bool background)
    {
        Assert.Equal(background, StartupArguments.IsBackground(args));
    }
}
