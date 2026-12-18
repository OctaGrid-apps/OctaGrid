using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OctaGrid.Client.Desktop.Services;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using Serilog.Events;

namespace OctaGrid.Client.Desktop.Tests;

public class DebugLoggingTests
{
    [Fact]
    public async Task The_log_level_is_Debug_only_while_developer_mode_and_debug_logging_are_both_on()
    {
        var store = new InMemorySettingsStore(new ClientSettings { IsDebugLogging = true });

        DesktopLogging.FollowSettings(store);
        Assert.Equal(LogEventLevel.Information, DesktopLogging.LevelSwitch.MinimumLevel);

        await store.UpdateAsync(s => s with { IsDeveloperMode = true }, TestContext.Current.CancellationToken);
        Assert.Equal(LogEventLevel.Debug, DesktopLogging.LevelSwitch.MinimumLevel);

        await store.UpdateAsync(s => s with { IsDebugLogging = false }, TestContext.Current.CancellationToken);
        Assert.Equal(LogEventLevel.Information, DesktopLogging.LevelSwitch.MinimumLevel);
    }

    [Fact]
    public void Debug_messages_of_services_are_not_filtered_out_before_the_level_switch()
    {
        using var services = new ServiceCollection().AddDesktopLogging().BuildServiceProvider();

        var filter = services.GetRequiredService<IOptions<LoggerFilterOptions>>().Value;

        Assert.Equal(LogLevel.Debug, filter.MinLevel);
    }
}
