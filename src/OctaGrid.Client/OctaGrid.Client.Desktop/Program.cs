using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Agent.Core.Extensions;
using OctaGrid.Application.Secrets;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Desktop.Services;
using OctaGrid.Client.Local;
using OctaGrid.Client.Services;
using Serilog;
using Velopack;

namespace OctaGrid.Client.Desktop;

internal sealed class Program
{
    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ =>
            {
                UninstallCleanup.DeleteFolder(LocalModeFolders.FileCache);
                RunKeyStartupLaunch.Remove();
                WindowsNotifications.Unregister();
            })
            .OnAfterUpdateFastCallback(_ => InstalledAppEntry.ShowFullVersion())
            .Run();

        // Checked before logging starts: when OctaGrid is already running, this process only asks it to show its window
        // and exits, and should not create a log file.
        using var instance = SingleInstance.TryStart(DesktopDataPaths.DataFolder, StartupArguments.IsRestarted(args));
        if (instance is null)
        {
            return;
        }

        // Setup.exe writes the entry after its install hook, so a new install is corrected on its first start.
        InstalledAppEntry.ShowFullVersion();

        DesktopLogging.Initialize();
        Log.Information("Starting OctaGrid Desktop {Version}...", Helper.GetInfoVersion());
        Log.Information("Logs directory: {LogsDirectory}", DesktopDataPaths.LogsFolder);

        try
        {
            var services = new ServiceCollection();
            services.AddSingleton(instance.Activation);
            services.AddDesktopConfiguration();
            services.AddDesktopLogging();
            services.AddSingleton<ICurrentUserAccessor, CurrentUserAccessor>();
            services.AddSingleton<IAppSettingsStore>(sp =>
            {
                var store = ActivatorUtilities.CreateInstance<JsonClientSettingsStore>(sp);
                DesktopLogging.FollowSettings(store);
                return store;
            });
            services.AddSingleton<IDeveloperModePolicy, SettingsDeveloperModePolicy>();
            services.AddSingleton<ISecretKeySource, WindowsSecretKeySource>();
            services.AddSingleton<IBackdropCapabilities, WindowsBackdropCapabilities>();
            services.AddSingleton<ILogsFolderLauncher, DesktopLogsFolderLauncher>();
            services.AddSingleton<ISystemNotifications, WindowsNotifications>();
            services.AddSingleton<IProcessEfficiency, WindowsProcessEfficiency>();

            var packaged = PackageEnvironment.IsRunningAsPackaged();
            if (packaged)
            {
                services.AddSingleton<IUpdateService, StoreUpdateService>();
                services.AddSingleton<IStartupLaunch, StoreStartupLaunch>();
            }
            else
            {
                services.AddSingleton<IUpdateService, VelopackUpdateService>();
                services.AddSingleton<IStartupLaunch, RunKeyStartupLaunch>();
            }

            // A start from the Run key (Setup.exe install) already has --background on its command line. The MSIX
            // startup task cannot pass arguments, so --background is added here when Windows started the app for that
            // task.
            if (packaged && StoreStartupLaunch.WasStartedAtSignIn() && !StartupArguments.IsBackground(args))
            {
                args = [.. args, StartupArguments.Background];
            }

            services.AddSlicerUploads();
            services.AddLocalMode();

            BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "OctaGrid Desktop terminated unexpectedly");
            throw;
        }
        finally
        {
            Log.Information("OctaGrid Desktop shutting down.");
            Log.CloseAndFlush();
        }
    }
}
