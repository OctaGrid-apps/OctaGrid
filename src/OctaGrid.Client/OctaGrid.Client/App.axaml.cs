using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;

namespace OctaGrid.Client;

public partial class App : Application
{
    // Bounded, so a save that hangs cannot keep the app from exiting.
    private static readonly TimeSpan SettingsSaveTimeout = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _cts = new();
    private bool _exitRequested;
    private bool _stopping;
    private bool _stopped;
    private bool _sessionEnding;

    /// <summary>
    /// The application container. Set once at startup and used only by the application root to create
    /// the first view model; it is null in the designer and in tests that build their own view models.
    /// </summary>
    public static IServiceProvider? Services { get; set; }

    public static void RegisterAppServices(IServiceCollection services)
    {
        try
        {
            services.AddLogging();
            services.AddSingleton<IClientMessageHandler, MessageHandler>();
            services.AddSingleton<PrinterAlerts>();
            services.AddSingleton<INotificationService, NotificationService>();
            services.AddSingleton<UnhandledErrorReporter>();
            services.AddSingleton<IByteArrayImageCache, ByteArrayImageCache>();
            services.AddSingleton<ITemperatureHistoryStore, TemperatureHistoryStore>();
            services.AddSingleton<PrinterTelemetryArrivals>();
            services.AddSingleton<PrinterWatcher>();
            services.AddSingleton<ApplicationState>();
            services.AddSingleton<AgentDirectory>();
            services.AddSingleton<ConnectorCatalog>();
            services.AddSingleton<WorkspacePermissions>();
            services.AddSingleton<PrintRepeatServices>();
            services.AddSingleton<SlicerUploadAlerts>();
            services.AddSingleton<ClientRuntimeHost>();
            services.AddSingleton<IClientRuntime, UpdateChecks>();
            services.AddSingleton<IAppRestarter, AppRestarter>();
            services.AddSingleton<IReleaseNotesViewer, ReleaseNotesViewer>();
            services.AddSingleton<ICameraWindows, CameraWindows>();

            // ViewModels: registered here so Views resolve them from the container instead of
            // `new`-ing them up, which is what lets each ViewModel declare its real dependencies
            // via its own constructor instead of reaching into App.Services itself.
            services.AddTransient<StartupViewModel>();
            services.AddTransient<MainViewModel>();
            services.AddTransient<AgentListViewModel>();
            services.AddTransient<SlicerInboxViewModel>();
            services.AddTransient<LibraryViewModel>();
            services.AddTransient<PrintHistoryViewModel>();
            services.AddTransient<PrinterListViewModel>();
            services.AddTransient<WorkspaceListViewModel>();
            services.AddTransient<DashboardsViewModel>();
            services.AddTransient<SlicerSettingsViewModel>();
            services.AddTransient<SettingsViewModel>();
            services.AddTransient<SafetyDisclaimerViewModel>();

            // A scoped service (the Local mode database context and the services over it) resolved from the
            // root would silently live for the whole process; this makes that an error instead. A registration with a
            // dependency nobody registered fails here, at startup, rather than when something first asks for it.
            var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
            Services = provider;

            var logger = provider.GetService<ILogger<App>>() ?? NullLogger<App>.Instance;
            logger.LogInformation("Application services registered successfully");
        }
        catch (Exception ex)
        {
            Trace.TraceError(ex.ToString());
            throw;
        }
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        Logger.LogInformation("Application initialized");

#if DEBUG
        this.AttachDeveloperTools(options =>
        {
            if (Services?.GetService<ILoggerFactory>() is { } loggerFactory)
            {
                options.AddMicrosoftLoggerObservable(loggerFactory, LogLevel.Debug);
            }
        });
#endif
    }

    private IBackdropCapabilities _backdropCapabilities = new NullBackdropCapabilities();
    private ClientSettings? _appliedSettings;
    private Avalonia.Markup.Xaml.Styling.StyleInclude? _solidBackdrop;

    /// <summary>
    /// Applies the theme variant and backdrop to the window. Settings change for many unrelated reasons (filters, the
    /// selected workspace), so nothing happens unless the theme or the transparency preference actually changed.
    /// </summary>
    private void ApplyAppearance(Window window, ClientSettings settings)
    {
        if (_appliedSettings is { } applied
            && applied.ElementTheme == settings.ElementTheme
            && applied.TransparencyEffects == settings.TransparencyEffects)
        {
            return;
        }

        _appliedSettings = settings;
        window.ApplyTheme(settings, _backdropCapabilities.IsTransparencySupported);
        // Windows other than the main one (release notes, dialogs) follow the app's variant, not the main window's.
        RequestedThemeVariant = window.RequestedThemeVariant;
        UpdateSolidBackdrop(window);
    }

    /// <summary>
    /// The theme is translucent so the OS backdrop (Mica) shows through. SolidBackdrop replaces the window and surface
    /// brushes with opaque ones unless the window really got Mica: the OS can refuse it even on Windows 11 (transparency
    /// switched off in Windows, power saver, remote desktop), and a transparent window without a backdrop is unreadable.
    /// </summary>
    private void UpdateSolidBackdrop(Window window)
    {
        var mica = _appliedSettings is { TransparencyEffects: true }
            && _backdropCapabilities.IsTransparencySupported
            && window.ActualTransparencyLevel == WindowTransparencyLevel.Mica;
        SetSolidBackdrop(!mica);
    }

    /// <summary>
    /// The overlay is appended on purpose: it has to come after every other style so its brushes win. Keep it
    /// the last thing added to <see cref="Application.Styles"/> if more styles are ever added at runtime.
    /// </summary>
    private void SetSolidBackdrop(bool solid)
    {
        if (solid == (_solidBackdrop is not null))
        {
            return;
        }

        if (solid)
        {
            _solidBackdrop = new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://OctaGrid.Client/"))
            {
                Source = new Uri("avares://OctaGrid.Client/Styles/Themes/SolidBackdrop.axaml")
            };
            Styles.Add(_solidBackdrop);
        }
        else
        {
            Styles.Remove(_solidBackdrop!);
            _solidBackdrop = null;
        }
    }

    private static ILogger Logger => Services?.GetService<ILogger<App>>() ?? NullLogger<App>.Instance;

    public override void OnFrameworkInitializationCompleted()
    {
        // View models are matched to their views by type (see ViewLocator). Pages and dialogs never
        // look their own view model up: whoever shows a view supplies it.
        DataTemplates.Add(new ViewLocator(typeof(App).Assembly));

        // The designer and tests have no container; they create the view models they need directly.
        if (Services is not { } services)
        {
            SetSolidBackdrop(solid: true);
            base.OnFrameworkInitializationCompleted();
            return;
        }

        var logger = Logger;
        logger.LogInformation("Framework initialization started with lifetime: {Lifetime}", ApplicationLifetime?.GetType().Name);

        // An exception that escapes a command or a handler would otherwise end the app without a word to the user.
        var errorReporter = services.GetRequiredService<UnhandledErrorReporter>();
        Dispatcher.UIThread.UnhandledException += (_, e) => e.Handled = errorReporter.Report(e.Exception);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settingsStore = services.GetRequiredService<IAppSettingsStore>();

            // Local mode is the only mode until Remote mode exists; this also overrides a settings file that names another.
            settingsStore.StartUpdate(s => s with
            {
                Mode = ClientMode.Local,
                AskToSelectClientMode = false
            }, logger);

            var settings = settingsStore.ClientSettings;
            logger.LogInformation("Client settings loaded: Mode={Mode}", settings.Mode);
            _backdropCapabilities = services.GetService<IBackdropCapabilities>() ?? _backdropCapabilities;

            desktop.Exit += (s, e) =>
            {
                logger.LogInformation("Desktop application exit requested");
                _cts.Cancel();
                _cts.Dispose();
            };

            // The window opens at once with the startup view, and shows the main view once the mode is ready.
            var startup = services.GetRequiredService<StartupViewModel>();
            var mainWindow = new MainWindow { DataContext = startup };
            AttachNotificationsWhenLoaded(mainWindow, services);
            // Posted, so a failure to build the main view reaches the unhandled-error reporter instead of the startup task.
            startup.Ready += (_, _) => Dispatcher.UIThread.Post(() => ShowMainView(mainWindow, services, desktop.Args, settings, logger));
            var runtimes = services.GetRequiredService<ClientRuntimeHost>();
            // Closing the last window does not end the app; only desktop.Shutdown() does. With the window hidden in the
            // tray, the app keeps running and printers stay monitored.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var trayIcon = CreateTrayIcon(() => ShowMainWindow(desktop, mainWindow), () => _ = ExitAsync(desktop, runtimes, settingsStore), settings.CloseToTray);
            settingsStore.SettingsChanged += (_, changed) =>
            {
                ApplyAppearance(mainWindow, changed);
                trayIcon.IsVisible = changed.CloseToTray;
            };
            var systemNotifications = services.GetService<ISystemNotifications>() ?? new NullSystemNotifications();
            HideOrExitOnClose(mainWindow, desktop, runtimes, settingsStore, systemNotifications, services.GetRequiredService<IUpdateService>(), services.GetRequiredService<ICameraWindows>());
            if (services.GetService<IAppActivation>() is { } activation)
            {
                activation.ShowRequested += (_, _) => Dispatcher.UIThread.Post(() => ShowMainWindow(desktop, mainWindow));
            }

            systemNotifications.Activated += (_, _) => Dispatcher.UIThread.Post(() => ShowMainWindow(desktop, mainWindow));
            FollowBackground(mainWindow, services.GetRequiredService<PrinterAlerts>(), services.GetRequiredService<ApplicationState>(), services.GetRequiredService<ICameraWindows>(), services.GetService<IProcessEfficiency>());

            if (StartupArguments.IsBackground(desktop.Args) && settings.CloseToTray)
            {
                // Started at sign-in: the window stays hidden. The lifetime shows the window set as MainWindow when the
                // app starts, so MainWindow is set only when the user first opens the window (ShowMainWindow).
                logger.LogInformation("Started at sign-in: staying in the tray");
                ShowWhenStartupFails(startup, desktop, mainWindow);
            }
            else
            {
                if (StartupArguments.IsBackground(desktop.Args))
                {
                    mainWindow.WindowState = WindowState.Minimized;
                }

                desktop.MainWindow = mainWindow;
            }

            _ = startup.StartAsync(_cts.Token);

            logger.LogInformation("Applying theme {ElementTheme} to main window", settings.ElementTheme);
            var window = mainWindow;
            window.PropertyChanged += (_, e) =>
            {
                if (e.Property == TopLevel.ActualTransparencyLevelProperty)
                {
                    UpdateSolidBackdrop(window);
                }
            };
            ApplyAppearance(window, settings);
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime singleViewFactoryApplicationLifetime)
        {
            logger.LogInformation("Configuring activity application lifetime main view factory");
            singleViewFactoryApplicationLifetime.MainViewFactory = () =>
            {
                var view = new MainView { DataContext = services.GetRequiredService<MainViewModel>() };
                AttachNotificationsWhenLoaded(view, services);
                return view;
            };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleViewPlatform)
        {
            logger.LogInformation("Configuring single view application lifetime main view");
            var view = new MainView { DataContext = services.GetRequiredService<MainViewModel>() };
            AttachNotificationsWhenLoaded(view, services);
            singleViewPlatform.MainView = view;
        }

        base.OnFrameworkInitializationCompleted();
        logger.LogInformation("Framework initialization completed");
    }

    /// <summary>Notifications need the view's overlay layer, which exists only once the view is loaded.</summary>
    private static void AttachNotificationsWhenLoaded(Control view, IServiceProvider services)
    {
        var notifications = services.GetRequiredService<INotificationService>();
        view.Loaded += (_, _) =>
        {
            if (TopLevel.GetTopLevel(view) is { } topLevel)
            {
                notifications.Attach(topLevel);
            }
        };
    }

    private TrayIcon CreateTrayIcon(Action show, Action exit, bool visible)
    {
        var open = new NativeMenuItem("Open OctaGrid");
        open.Click += (_, _) => show();
        var exitItem = new NativeMenuItem("Exit");
        exitItem.Click += (_, _) => exit();

        var trayIcon = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://OctaGrid.Client/Assets/OctaGrid-logo.ico"))),
            ToolTipText = "OctaGrid",
            Menu = new NativeMenu { Items = { open, new NativeMenuItemSeparator(), exitItem } },
            IsVisible = visible
        };
        trayIcon.Clicked += (_, _) => show();
        TrayIcon.SetIcons(this, [trayIcon]);
        return trayIcon;
    }

    private static void ShowMainWindow(IClassicDesktopStyleApplicationLifetime desktop, Window window)
    {
        desktop.MainWindow ??= window;
        window.Show();
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
    }

    /// <summary>
    /// Keeps things in step with whether the user can see the window. While it is hidden or minimized, printer alerts are
    /// shown as Windows notifications, the process runs in Windows efficiency mode and the printer page's camera stops.
    /// While it is visible, none of these.
    /// </summary>
    private static void FollowBackground(
        Window window, PrinterAlerts alerts, ApplicationState state, ICameraWindows cameraWindows, IProcessEfficiency? efficiency)
    {
        void Update()
        {
            var background = !window.IsVisible || window.WindowState == WindowState.Minimized;
            alerts.IsAppInBackground = background;
            state.IsInBackground = background;
            efficiency?.SetEfficiencyMode(background && !cameraWindows.IsAnyOpen);
        }

        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty)
            {
                Update();
            }
        };
        cameraWindows.Changed += (_, _) => Update();
        Update();
    }

    /// <summary>
    /// When the app started hidden in the tray and its startup fails, shows the window so the user can see the error
    /// and retry.
    /// </summary>
    private static void ShowWhenStartupFails(StartupViewModel startup, IClassicDesktopStyleApplicationLifetime desktop, Window window)
    {
        startup.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StartupViewModel.HasError) && startup.HasError)
            {
                Dispatcher.UIThread.Post(() => ShowMainWindow(desktop, window));
            }
        };
    }

    /// <summary>
    /// Handles the main window closing, as <see cref="MainWindowClosing.Decide" /> decides: hide it to the tray, quit
    /// after the client runtimes have stopped (so printer sessions end before the process does), or let it close at
    /// once while Windows signs out or shuts down.
    /// </summary>
    private void HideOrExitOnClose(
        Window window,
        IClassicDesktopStyleApplicationLifetime desktop,
        ClientRuntimeHost runtimes,
        IAppSettingsStore settingsStore,
        ISystemNotifications notifications,
        IUpdateService updates,
        ICameraWindows cameraWindows)
    {
        // Avalonia raises ShutdownRequested when Windows signs out or shuts down, and for TryShutdown(). This app never
        // calls TryShutdown(): its exits call Shutdown(), which does not raise the event. So here it always means
        // Windows is ending the session. The runtimes are told to stop but not waited for: waiting would hold up the
        // close, and Windows would list OctaGrid as blocking the sign-out.
        desktop.ShutdownRequested += (_, e) =>
        {
            if (e.Cancel || _stopping)
            {
                return;
            }

            _sessionEnding = true;
            _exitRequested = true;
            Logger.LogInformation("Windows is ending the session: stopping client runtimes");
            _cts.Cancel();
            _ = runtimes.StopAsync(ClientRuntimeHost.StopTimeout);
        };

        window.Closing += async (_, e) =>
        {
            var action = MainWindowClosing.Decide(
                settingsStore.ClientSettings.CloseToTray, _exitRequested, _stopped, _sessionEnding, e.CloseReason);
            if (action == MainWindowCloseAction.Close)
            {
                return;
            }

            e.Cancel = true;
            if (action == MainWindowCloseAction.ExitFirst)
            {
                await ExitAsync(desktop, runtimes, settingsStore);
                return;
            }

            Logger.LogInformation("Main window hidden to the tray");
            window.Hide();
            if (!settingsStore.ClientSettings.TrayNoticeShown)
            {
                notifications.Show("OctaGrid is still running", "It keeps monitoring your printers. Open or exit it from its icon in the notification area.");
                settingsStore.StartUpdate(s => s with { TrayNoticeShown = true }, Logger);
            }

            // Velopack installs a downloaded update when the app exits. With the window in the tray the app may not
            // exit for days, so it restarts now into the update and comes back hidden in the tray. Not while a camera
            // window is open: the user still watches it, and it would not come back.
            if (!cameraWindows.IsAnyOpen && updates.RestartInBackgroundOnExit())
            {
                Logger.LogInformation("Restarting in the background to install the downloaded update");
                await ExitAsync(desktop, runtimes, settingsStore);
            }
        };
    }

    /// <summary>
    /// Stops the client runtimes and lets the settings still being saved finish, then shuts the app down. A call made
    /// while the app is already stopping returns at once.
    /// </summary>
    private async Task ExitAsync(IClassicDesktopStyleApplicationLifetime desktop, ClientRuntimeHost runtimes, IAppSettingsStore settingsStore)
    {
        _exitRequested = true;
        if (_stopping)
        {
            return;
        }

        _stopping = true;
        Logger.LogInformation("Exiting: stopping client runtimes");
        await _cts.CancelAsync();
        await runtimes.StopAsync(ClientRuntimeHost.StopTimeout);
        try
        {
            await settingsStore.WhenSavedAsync().WaitAsync(SettingsSaveTimeout);
        }
        catch (TimeoutException)
        {
            Logger.LogWarning("Exiting before the client settings finished saving");
        }

        _stopped = true;
        desktop.Shutdown();
    }

    private void ShowMainView(Window window, IServiceProvider services, IReadOnlyList<string>? args, ClientSettings settings, ILogger logger)
    {
        // Before the runtimes, which load and receive the files it announces.
        services.GetRequiredService<SlicerUploadAlerts>();

        // Each mode registers what it needs running: Local hosts the in-process agent,
        // Remote holds the server connection. App stays mode-agnostic.
        services.GetRequiredService<ClientRuntimeHost>().Start();

        _ = StartDeveloperModeAsync(services, args, settings, logger);
        _ = ApplyLaunchAtStartupAsync(services, logger, _cts.Token);
        _ = LoadConnectorsAsync(services, logger, _cts.Token);

        window.DataContext = services.GetRequiredService<MainViewModel>();
    }

    // Developer folder, loaded only in Developer mode: the folder comes from --extensions-dev, the environment or the saved setting, and the agent from
    // the setting or, with only one, that one. Modes that cannot load extensions (no extensions client) simply have
    // nothing to do.
    private static async Task StartDeveloperModeAsync(IServiceProvider services, IReadOnlyList<string>? args, ClientSettings settings, ILogger logger)
    {
        try
        {
            var folder = DeveloperMode.ResolveFolder(args, settings.DeveloperExtensionsFolder);
            if (folder is null
                || services.GetService<IExtensionsClient>() is not { } extensions
                || services.GetService<AgentDirectory>() is not { } directory)
            {
                return;
            }

            if (!settings.IsDeveloperMode)
            {
                logger.LogWarning("Developer folder {Folder} not loaded: Developer mode is off; turn it on in Settings > Advanced", folder);
                return;
            }

            var agents = await directory.GetAgentsAsync(CancellationToken.None);
            if (DeveloperMode.ChooseAgent(agents, settings.DeveloperExtensionsAgentId) is not { } agent)
            {
                logger.LogWarning("Developer mode for {Folder} not started: {AgentCount} agent(s) and none chosen for it; choose the folder again in Settings > Extensions",
                    folder, agents.Count);
                return;
            }

            var result = await extensions.SetDeveloperFolderAsync(agent.Id, folder, CancellationToken.None);
            logger.LogInformation("Developer mode for {Folder} on agent {AgentId}: {Success} {Message}", folder, agent.Id, result.Success, result.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to start developer mode");
        }
    }

    // At every start, not only when the setting changes: after an uninstall and a reinstall the startup entry is gone
    // while the setting is still on.
    private static async Task ApplyLaunchAtStartupAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            if (services.GetService<IStartupLaunch>() is not { IsSupported: true } startupLaunch)
            {
                return;
            }

            var enabled = services.GetRequiredService<IAppSettingsStore>().ClientSettings.LaunchAtStartup;
            var state = await startupLaunch.ApplyAsync(enabled, cancellationToken);
            logger.LogInformation("Start at sign-in: wanted {Enabled}, Windows says {State}", enabled, state);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to apply the start at sign-in setting");
        }
    }

    // In the background: the dashboard builds its cards again once the connectors are known.
    private static async Task LoadConnectorsAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            await services.GetRequiredService<ConnectorCatalog>().LoadAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load the connectors of the agents");
        }
    }
}
