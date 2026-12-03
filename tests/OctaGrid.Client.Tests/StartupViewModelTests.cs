using OctaGrid.Client.Contracts;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Tests;

public class StartupViewModelTests
{
    /// <summary>Fails the first <see cref="Failures"/> calls with <see cref="Error"/>, then succeeds.</summary>
    private sealed class FakeStartup : IClientStartup
    {
        public int Calls { get; private set; }

        public Exception Error { get; init; } = new IOException("The database is locked.");

        public int Failures { get; init; }

        public Task PrepareAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Calls <= Failures ? Task.FromException(Error) : Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Every_step_runs_before_the_main_view_is_shown()
    {
        var first = new FakeStartup();
        var second = new FakeStartup();
        var startup = new StartupViewModel([first, second]);
        var ready = 0;
        startup.Ready += (_, _) => ready++;

        await startup.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, ready);
        Assert.Equal((1, 1), (first.Calls, second.Calls));
        Assert.False(startup.IsBusy);
        Assert.False(startup.HasError);
    }

    [Fact]
    public async Task A_failed_step_shows_the_error_and_trying_again_can_succeed()
    {
        var step = new FakeStartup { Failures = 1 };
        var startup = new StartupViewModel([step]);
        var ready = 0;
        startup.Ready += (_, _) => ready++;

        await startup.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, ready);
        Assert.True(startup.HasError);
        Assert.Contains("The database is locked.", startup.Error);
        Assert.True(startup.RetryCommand.CanExecute(null));

        await startup.RetryCommand.ExecuteAsync(null);

        Assert.Equal(1, ready);
        Assert.False(startup.HasError);
    }
}
