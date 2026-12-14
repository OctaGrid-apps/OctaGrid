using OctaGrid.Client.Desktop.Services;

namespace OctaGrid.Client.Desktop.Tests;

/// <summary>
/// One OctaGrid per data folder. Each test takes and releases the mutex on the same thread, because only the thread
/// that took a mutex can release it.
/// </summary>
public sealed class SingleInstanceTests
{
    private static string NewDataFolder() => Path.Combine(Path.GetTempPath(), "octagrid-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void A_second_start_on_the_same_data_folder_hands_over_and_the_first_shows_its_window()
    {
        var folder = NewDataFolder();
        using var first = SingleInstance.TryStart(folder, restarted: false);
        Assert.NotNull(first);
        using var shown = new ManualResetEventSlim();
        first.Activation.ShowRequested += (_, _) => shown.Set();

        // Started on another thread, standing in for another process: the thread that holds the mutex would just take
        // it again.
        SingleInstance? second = null;
        var other = new Thread(() => second = SingleInstance.TryStart(folder, restarted: false));
        other.Start();
        other.Join();

        Assert.Null(second);
        Assert.True(shown.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_app_can_start_again_once_the_first_instance_ended()
    {
        var folder = NewDataFolder();
        SingleInstance.TryStart(folder, restarted: false)!.Dispose();

        using var again = SingleInstance.TryStart(folder, restarted: false);

        Assert.NotNull(again);
    }

    [Fact]
    public void Apps_on_different_data_folders_run_side_by_side()
    {
        using var first = SingleInstance.TryStart(NewDataFolder(), restarted: false);
        using var second = SingleInstance.TryStart(NewDataFolder(), restarted: false);

        Assert.NotNull(first);
        Assert.NotNull(second);
    }

    [Fact]
    public void The_instance_name_ignores_case_and_a_trailing_separator()
    {
        var folder = NewDataFolder();

        Assert.Equal(SingleInstance.InstanceName(folder), SingleInstance.InstanceName(folder.ToUpperInvariant() + Path.DirectorySeparatorChar));
    }
}
