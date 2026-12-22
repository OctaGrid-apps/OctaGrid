using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ILogger = Serilog.ILogger;

namespace OctaGrid.Client.Desktop.Services;

public static class DesktopLogging
{
    /// <summary>The level of the log file, changed while the app runs.</summary>
    public static LoggingLevelSwitch LevelSwitch { get; } = new(LogEventLevel.Information);

    /// <summary>Applies the Debug logging setting now and after every change.</summary>
    public static void FollowSettings(IAppSettingsStore settings)
    {
        Apply(settings.ClientSettings);
        settings.SettingsChanged += (_, changed) => Apply(changed);

        static void Apply(ClientSettings current) => LevelSwitch.MinimumLevel =
            current is { IsDeveloperMode: true, IsDebugLogging: true } ? LogEventLevel.Debug : LogEventLevel.Information;
    }

    public static IServiceCollection AddDesktopLogging(this IServiceCollection services)
    {
        services.AddLogging(builder =>
        {
            // Let Debug through to Serilog, where LevelSwitch decides; the default filter stops at Information.
            builder.SetMinimumLevel(LogLevel.Debug);
            builder.AddSerilog(Log.Logger, dispose: false);
        });

        return services;
    }

    public static ILogger Initialize()
    {
        var logger = CreateLogger(DesktopDataPaths.LogsFolder);
        Log.Logger = logger;

        AppDomain.CurrentDomain.ProcessExit += (sender, args) =>
        {
            Log.CloseAndFlush();
        };

        AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                Log.Fatal(ex, "Unhandled AppDomain exception");
            }
            else
            {
                Log.Fatal("Unhandled AppDomain exception: {ExceptionObject}", args.ExceptionObject);
            }
        };

        TaskScheduler.UnobservedTaskException += (sender, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };

        return logger;
    }

    /// <summary>Creates the logger that writes OctaGrid's log files to <paramref name="folder"/>.</summary>
    public static Logger CreateLogger(string folder)
    {
        var directory = Directory.CreateDirectory(folder);
        var logFilePath = Path.Combine(directory.FullName, "octagrid-.log");

        return new LoggerConfiguration()
            .MinimumLevel.ControlledBy(LevelSwitch)
            // The overrides stay fixed under Debug logging: framework messages can carry request URLs and query values.
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
            .MinimumLevel.Override("System.Net.Http", LogEventLevel.Warning)
            .MinimumLevel.Override("Avalonia", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.File(
                formatter: new LogRecordFormatter(),
                path: logFilePath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                shared: false,
                buffered: true,
                flushToDiskInterval: TimeSpan.FromSeconds(1))
            .CreateLogger();
    }
}
