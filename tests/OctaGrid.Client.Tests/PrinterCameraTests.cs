using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Controls;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Testing;

namespace OctaGrid.Client.Tests;

/// <summary>The camera card: off until enabled, and connected only while somebody can see the picture.</summary>
[Collection(UiCollection.Name)]
public sealed class PrinterCameraTests
{
    private readonly PrinterPageTabsTests.FakeCommands _commands = new() { Camera = new PrinterCamera { Rotation = 90 } };
    private readonly Guid _printerId = Guid.NewGuid();
    private readonly InMemorySettingsStore _settings = new();
    private readonly ManualTimeProvider _time = new();
    private readonly FakeWindows _windows = new();
    private readonly ApplicationState _app;

    public PrinterCameraTests()
    {
        _app = new ApplicationState(_settings);
    }

    private PrinterCameraViewModel Create() =>
        new(_printerId, () => "Voron", _commands, _settings, NullLogger.Instance, _windows, _app, _time);

    private Task<PrinterCameraViewModel> LoadedAsync() => LoadedAsync(enabled: true);

    private async Task<PrinterCameraViewModel> LoadedAsync(bool enabled)
    {
        var camera = Create();
        await camera.LoadAsync();
        if (enabled)
        {
            camera.EnableCommand.Execute(null);
        }

        return camera;
    }

    [Fact]
    public Task The_camera_is_off_and_not_connected_to_until_the_user_enables_it() => HeadlessUi.RunAsync(async () =>
    {
        var camera = await LoadedAsync(enabled: false);

        Assert.True(camera.IsAvailable);
        Assert.False(camera.IsEnabled);
        Assert.Equal(0, _commands.Watching);

        camera.EnableCommand.Execute(null);

        Assert.True(camera.IsShownHere);
        Assert.Equal(1, _commands.Watching);
        Assert.True(camera.Picture.IsLoading);
        _commands.SendPicture([1]);
        await Until(() => camera.Picture.Frame is [1]);
        Assert.False(camera.Picture.IsLoading);
        Assert.Equal(90, camera.Picture.Camera?.Rotation);
        camera.Stop();
    });

    [Fact]
    public Task The_choice_is_remembered_for_each_printer() => HeadlessUi.RunAsync(async () =>
    {
        (await LoadedAsync()).Stop();
        Assert.Equal([_printerId], _settings.ClientSettings.EnabledCameras);

        var again = await LoadedAsync(enabled: false);
        Assert.True(again.IsEnabled);
        Assert.Equal(1, _commands.Watching);
        var other = new PrinterCameraViewModel(Guid.NewGuid(), () => "Other", _commands, _settings, NullLogger.Instance);
        Assert.False(other.IsEnabled);

        again.DisableCommand.Execute(null);

        Assert.Empty(_settings.ClientSettings.EnabledCameras);
        Assert.Equal(0, _commands.Watching);
        again.Stop();
        other.Stop();
    });

    [Fact]
    public Task The_camera_stops_while_nobody_can_see_the_card() => HeadlessUi.RunAsync(async () =>
    {
        var camera = await LoadedAsync();
        _commands.SendPicture([1]);
        await Until(() => camera.Picture.Frame is not null);

        _app.IsInBackground = true;
        Assert.Equal(0, _commands.Watching);
        Assert.Null(camera.Picture.Frame);
        _app.IsInBackground = false;
        Assert.Equal(1, _commands.Watching);

        camera.IsTabShown = false;
        Assert.Equal(0, _commands.Watching);
        camera.IsTabShown = true;
        Assert.Equal(1, _commands.Watching);

        camera.Stop();
        Assert.Equal(0, _commands.Watching);
        _app.IsInBackground = true;
        _app.IsInBackground = false;
        Assert.Equal(0, _commands.Watching);
    });

    [Fact]
    public Task In_its_own_window_the_card_shows_no_picture_until_it_is_brought_back() => HeadlessUi.RunAsync(async () =>
    {
        var camera = await LoadedAsync();

        camera.OpenWindowCommand.Execute(null);

        Assert.Equal([(_printerId, "Voron")], _windows.Opened);
        Assert.True(camera.IsInWindow);
        Assert.False(camera.CanOpenWindow);
        Assert.Equal(0, _commands.Watching);

        camera.BringBackCommand.Execute(null);

        Assert.False(camera.IsInWindow);
        Assert.Equal(1, _commands.Watching);
        camera.Stop();
    });

    [Fact]
    public Task Disabling_the_camera_closes_its_window_and_closing_the_page_does_not() => HeadlessUi.RunAsync(async () =>
    {
        var camera = await LoadedAsync();
        camera.OpenWindowCommand.Execute(null);
        camera.Stop();
        Assert.True(_windows.IsOpen(_printerId));

        var again = await LoadedAsync(enabled: false);
        Assert.True(again.IsInWindow);
        again.DisableCommand.Execute(null);

        Assert.False(_windows.IsOpen(_printerId));
        again.Stop();
    });

    [Fact]
    public Task A_printer_without_a_camera_shows_no_card_and_one_that_was_offline_is_asked_again() => HeadlessUi.RunAsync(async () =>
    {
        _commands.Camera = null;
        Assert.False((await LoadedAsync()).IsAvailable);
        Assert.Equal(0, _commands.Watching);

        _commands.CameraFailure = new NotFoundException("The printer is not connected.");
        var camera = await LoadedAsync(enabled: false);
        Assert.False(camera.IsAvailable);

        _commands.CameraFailure = null;
        _commands.Camera = new PrinterCamera();
        await camera.LoadAsync();
        Assert.True(camera.IsAvailable);
        camera.Stop();
    });

    [Fact]
    public Task A_late_answer_without_a_camera_does_not_hide_the_camera() => HeadlessUi.RunAsync(async () =>
    {
        var late = new TaskCompletionSource<PrinterCamera?>();
        _commands.CameraAnswer = late.Task;
        var camera = Create();
        var first = camera.LoadAsync();
        _commands.CameraAnswer = null;
        await camera.LoadAsync();
        Assert.True(camera.IsAvailable);

        late.SetResult(null);
        await first;

        Assert.True(camera.IsAvailable);
        camera.Stop();
    });

    [Fact]
    public Task A_choice_that_could_not_be_saved_closes_the_window_too() => HeadlessUi.RunAsync(async () =>
    {
        var settings = new HeldSettingsStore();
        var camera = new PrinterCameraViewModel(_printerId, () => "Voron", _commands, settings, NullLogger.Instance, _windows, _app, _time);
        await camera.LoadAsync();
        camera.EnableCommand.Execute(null);
        camera.OpenWindowCommand.Execute(null);
        Assert.True(_windows.IsOpen(_printerId));

        (await settings.NextSaveAsync()).SetException(new IOException("The disk is full."));
        await Until(() => !camera.IsEnabled);

        Assert.False(_windows.IsOpen(_printerId));
        camera.Stop();
    });

    [Fact]
    public Task A_failure_replaces_the_picture_and_the_camera_is_tried_again() => HeadlessUi.RunAsync(async () =>
    {
        var camera = await LoadedAsync();
        _commands.SendPicture([1]);
        await Until(() => camera.Picture.Frame is not null);

        var waiting = _time.NextTimerCreated();
        _commands.FailCamera(new CameraUnavailableException("The camera did not answer in time."));
        await Until(() => camera.Picture.ErrorMessage is not null);
        Assert.Equal("The camera did not answer in time.", camera.Picture.ErrorMessage);
        Assert.Null(camera.Picture.Frame);

        await waiting;
        _time.Advance(CameraPictureViewModel.RetryDelay);
        await Until(() => _commands.Watching == 1);
        _commands.SendPicture([2]);
        await Until(() => camera.Picture.Frame is [2]);
        Assert.Null(camera.Picture.ErrorMessage);
        camera.Stop();
    });

    [Fact]
    public Task An_unexpected_error_is_not_shown_as_it_is() => HeadlessUi.RunAsync(async () =>
    {
        var camera = await LoadedAsync();

        _commands.FailCamera(new InvalidOperationException("secret detail"));
        await Until(() => camera.Picture.ErrorMessage is not null);

        Assert.DoesNotContain("secret", camera.Picture.ErrorMessage, StringComparison.Ordinal);
        camera.Stop();
    });

    [Fact]
    public Task Each_printer_gets_one_window_that_is_connected_while_it_is_open() => HeadlessUi.RunAsync(async () =>
    {
        var windows = new CameraWindows(_commands, NullLogger<CameraPictureViewModel>.Instance);
        var changes = 0;
        windows.Changed += (_, _) => changes++;

        windows.Open(_printerId, "Voron");
        windows.Open(_printerId, "Voron");

        Assert.True(windows.IsOpen(_printerId));
        Assert.True(windows.IsAnyOpen);
        Assert.Equal(1, _commands.Watching);
        Assert.Equal(1, changes);

        windows.Close(_printerId);
        await Until(() => _commands.Watching == 0);

        Assert.False(windows.IsOpen(_printerId));
        Assert.False(windows.IsAnyOpen);
        Assert.Equal(2, changes);
    });

    [Theory]
    [InlineData(ConnectorCapabilities.Camera, true)]
    [InlineData(ConnectorCapabilities.None, false)]
    public Task The_page_shows_the_card_only_for_a_printer_with_a_camera(ConnectorCapabilities capabilities, bool expected) => HeadlessUi.RunAsync(async () =>
    {
        var (page, commands, item) = PrinterPageTabsTests.Create(capabilities, state: UniversalPrinterState.Offline);
        commands.Camera = new PrinterCamera();
        item.State = UniversalPrinterState.Idle;
        var window = new Window { Width = 900, Height = 900, Content = new PrinterPageView { DataContext = page } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        await Task.Yield();

        var card = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CameraCard");

        Assert.Equal(expected, card.IsEffectivelyVisible);
        Assert.Equal(expected, card.GetVisualDescendants().OfType<Button>().Any(b => b.Content is "Enable camera" && b.IsEffectivelyVisible));
        window.Close();
        page.Stop();
    });

    [Theory]
    [InlineData(0, false, false, 0, 0, 200, 100)]
    [InlineData(90, false, false, 100, 0, 0, 200)]
    [InlineData(180, false, false, 200, 100, 0, 0)]
    [InlineData(270, false, false, 0, 200, 100, 0)]
    [InlineData(0, true, false, 200, 0, 0, 100)]
    [InlineData(0, false, true, 0, 100, 200, 0)]
    // Turned first and mirrored then, as web interfaces do it.
    [InlineData(90, true, false, 0, 0, 100, 200)]
    public void A_picture_is_turned_then_mirrored(int rotation, bool horizontal, bool vertical, double left, double top, double right, double bottom)
    {
        var camera = new PrinterCamera { Rotation = rotation, FlipHorizontal = horizontal, FlipVertical = vertical };
        var area = rotation is 90 or 270 ? new Size(100, 200) : new Size(200, 100);

        var placement = CameraImage.Placement(new Size(400, 200), area, camera);

        // Where the picture's own top left and bottom right corners end up.
        AssertClose(new Point(left, top), new Point(0, 0).Transform(placement));
        AssertClose(new Point(right, bottom), new Point(400, 200).Transform(placement));
    }

    private static void AssertClose(Point expected, Point actual)
    {
        Assert.Equal(expected.X, actual.X, tolerance: 1e-6);
        Assert.Equal(expected.Y, actual.Y, tolerance: 1e-6);
    }

    private static async Task Until(Func<bool> condition)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            limit.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    private sealed class FakeWindows : ICameraWindows
    {
        private readonly HashSet<Guid> _open = [];

        public bool IsAnyOpen => _open.Count > 0;

        public event EventHandler? Changed;

        public List<(Guid PrinterId, string Name)> Opened { get; } = [];

        public void Close(Guid printerId)
        {
            _open.Remove(printerId);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public bool IsOpen(Guid printerId) => _open.Contains(printerId);

        public void Open(Guid printerId, string printerName)
        {
            Opened.Add((printerId, printerName));
            _open.Add(printerId);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
