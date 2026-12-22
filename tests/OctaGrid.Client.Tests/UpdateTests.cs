using System.Threading.Channels;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Tests;

public class UpdateTests
{
    private sealed class FakeUpdateService : IUpdateService
    {
        private readonly TaskCompletionSource _downloadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public UpdateChannel Channel { get; init; } = UpdateChannel.Velopack;

        public bool IsUpdateSupported => true;

        public Task DownloadStarted => _downloadStarted.Task;

        public Task<AppUpdateInfo> CheckForUpdatesAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new AppUpdateInfo(true, "1.0.0", "1.1.0", null, null));

        /// <summary>Reports 40% and then waits until the download is cancelled.</summary>
        public async Task DownloadAndApplyUpdateAsync(AppUpdateInfo updateInfo, Action<int>? progressCallback, CancellationToken cancellationToken)
        {
            progressCallback?.Invoke(40);
            _downloadStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public Task OpenStoreListingAsync() => Task.CompletedTask;
    }

    private static (SettingsViewModel ViewModel, FakeUpdateService Service) Create(UpdateChannel channel = UpdateChannel.Velopack)
    {
        var service = new FakeUpdateService { Channel = channel };
        var state = new ApplicationState(new InMemorySettingsStore())
        {
            AvailableUpdate = new AppUpdateInfo(true, "1.0.0", "1.1.0", "<p>Notes</p>", null),
        };
        return (new SettingsViewModel(new InMemorySettingsStore(), state, service), service);
    }

    [Fact]
    public async Task Checking_for_updates_is_disabled_while_the_update_downloads()
    {
        var (viewModel, service) = Create();
        Assert.True(viewModel.CheckForUpdatesCommand.CanExecute(null));

        var update = viewModel.ApplyUpdateCommand.ExecuteAsync(null);
        await service.DownloadStarted;

        Assert.False(viewModel.CheckForUpdatesCommand.CanExecute(null));
        Assert.False(viewModel.ApplyUpdateCommand.CanExecute(null));

        viewModel.ApplyUpdateCancelCommand.Execute(null);
        await update;

        Assert.True(viewModel.CheckForUpdatesCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cancelling_the_download_returns_to_an_available_update()
    {
        var (viewModel, service) = Create();

        var update = viewModel.ApplyUpdateCommand.ExecuteAsync(null);
        await service.DownloadStarted;
        Assert.True(viewModel.CanCancelUpdate);

        viewModel.ApplyUpdateCancelCommand.Execute(null);
        await update;

        Assert.False(viewModel.IsUpdating);
        Assert.False(viewModel.CanCancelUpdate);
        Assert.Equal(UpdateStatus.UpdateAvailable, viewModel.UpdateStatus);
        Assert.Equal(0, viewModel.UpdateProgress);
        Assert.Contains("cancelled", viewModel.UpdateStatusText);
        Assert.True(viewModel.ApplyUpdateCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_microsoft_store_update_cannot_be_cancelled()
    {
        var (viewModel, service) = Create(UpdateChannel.MicrosoftStore);

        var update = viewModel.ApplyUpdateCommand.ExecuteAsync(null);
        await service.DownloadStarted;

        Assert.True(viewModel.IsUpdating);
        Assert.False(viewModel.CanCancelUpdate);

        viewModel.ApplyUpdateCancelCommand.Execute(null);
        await update;
    }

    /// <summary>Holds each check until the test answers it.</summary>
    private sealed class HeldChecksService : IUpdateService
    {
        private readonly Channel<TaskCompletionSource<AppUpdateInfo>> _checks = System.Threading.Channels.Channel.CreateUnbounded<TaskCompletionSource<AppUpdateInfo>>();

        public UpdateChannel Channel => UpdateChannel.Velopack;

        public bool IsUpdateSupported => true;

        public bool SupportsPreReleaseUpdates => true;

        public ValueTask<TaskCompletionSource<AppUpdateInfo>> NextCheckAsync() => _checks.Reader.ReadAsync(TestContext.Current.CancellationToken);

        public Task<AppUpdateInfo> CheckForUpdatesAsync(CancellationToken cancellationToken)
        {
            var check = new TaskCompletionSource<AppUpdateInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            _checks.Writer.TryWrite(check);
            return check.Task.WaitAsync(cancellationToken);
        }

        public Task DownloadAndApplyUpdateAsync(AppUpdateInfo updateInfo, Action<int>? progressCallback, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task OpenStoreListingAsync() => Task.CompletedTask;
    }

    [Fact]
    public async Task A_check_running_when_the_pre_release_choice_changes_looks_again_and_shows_only_the_new_result()
    {
        var settings = new InMemorySettingsStore();
        var state = new ApplicationState(settings);
        var service = new HeldChecksService();
        var viewModel = new SettingsViewModel(settings, state, service);

        var check = viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        var first = await service.NextCheckAsync();

        viewModel.ReceivePreReleaseUpdates = true;
        first.SetResult(new AppUpdateInfo(true, "1.0.0", "1.1.0", null, null));

        var next = service.NextCheckAsync().AsTask();
        Assert.Same(next, await Task.WhenAny(next, check));
        var second = await next;
        Assert.Null(state.AvailableUpdate);
        second.SetResult(new AppUpdateInfo(true, "1.0.0", "1.2.0-beta.1", null, null));
        await check;

        Assert.Equal("1.2.0-beta.1", state.AvailableUpdate?.TargetVersion);
        Assert.Equal("1.2.0-beta.1", viewModel.AvailableUpdate?.TargetVersion);
        Assert.True(settings.ClientSettings.ReceivePreReleaseUpdates);
    }

    [Fact]
    public async Task A_pre_release_choice_that_cannot_be_saved_goes_back_and_drops_the_update_found_for_it()
    {
        var settings = new HeldSettingsStore();
        var state = new ApplicationState(settings);
        var service = new HeldChecksService();
        var viewModel = new SettingsViewModel(settings, state, service)
        {
            ReceivePreReleaseUpdates = true
        };
        var found = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ApplicationState.AvailableUpdate) && state.AvailableUpdate is not null)
            {
                found.TrySetResult();
            }
        };
        // The check finds the update while the choice is still saving.
        var check = viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        (await service.NextCheckAsync()).SetResult(new AppUpdateInfo(true, "1.0.0", "1.2.0-beta.1", null, null));
        await found.Task.WaitAsync(TestContext.Current.CancellationToken);

        // Not downloaded while the choice that let it be offered may still be taken back.
        Assert.False(viewModel.ApplyUpdateCommand.CanExecute(null));

        // The offer is cleared after the switch goes back, so this waits for the offer.
        var offerCleared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.AvailableUpdate) && viewModel.AvailableUpdate is null)
            {
                offerCleared.TrySetResult();
            }
        };
        (await settings.NextSaveAsync()).SetException(new IOException("Disk full."));
        await offerCleared.Task.WaitAsync(TestContext.Current.CancellationToken);
        await check;

        Assert.False(viewModel.ReceivePreReleaseUpdates);
        Assert.Null(state.AvailableUpdate);
        Assert.Null(viewModel.AvailableUpdate);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_release_notes_page_takes_its_colors_from_the_theme_and_leaves_the_background_to_the_dialog(bool dark)
    {
        var html = ReleaseNotesViewer.BuildHtml("<p>Notes</p>", dark, "#112233", "#445566");

        Assert.Contains("color: #112233", html);
        Assert.Contains("a { color: #445566", html);
        Assert.Contains($"content=\"{(dark ? "dark" : "light")}\"", html);
        Assert.Contains("<p>Notes</p>", html);

        // The dialog's DefaultBackground paints the window and the web view; the page must not cover it.
        Assert.DoesNotContain("background:", html.Replace("color-mix", string.Empty).Split("code, pre")[0]);
    }
}
