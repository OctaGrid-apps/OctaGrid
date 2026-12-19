using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.DesignTime;

/// <summary>
/// Ready-made view models with sample data for the designer (<c>&lt;Design.DataContext&gt;</c>) and for tests.
/// They are built directly from in-memory parts, so the designer needs no service container.
/// </summary>
internal static class DesignData
{
    private static readonly DesignOctaGridClient Client = new();
    // The disclaimer is marked as accepted: otherwise the main view would open the modal disclaimer
    // every time the designer (re)loads it, for example when the preview is zoomed.
    private static readonly InMemorySettingsStore Settings = new(new ClientSettings { IsSafetyDisclaimerAccepted = true });
    private static readonly DesignPrinterCommandsClient PrinterCommands = new();
    private static readonly DesignExtensionsClient Extensions = new();
    private static readonly DesignLibraryClient LibraryClient = new();
    private static readonly DesignPrintHistoryClient HistoryClient = new();
    private static readonly NullUpdateService Updates = new();
    private static readonly NotificationService Notifications = new();
    private static readonly ByteArrayImageCache Images = new();

    /// <summary>The application state with the sample workspace selected.</summary>
    public static ApplicationState State { get; } = new(Settings)
    {
        SelectedWorkspace = new Workspace
        {
            Id = DesignOctaGridClient.DefaultWorkspaceId,
            Name = "Default Workspace",
        },
    };

    public static AgentListViewModel Agents => new(Client, State);

    public static DashboardsViewModel Dashboards => new(Client, Client, State, PrinterCommands, Images, Settings, Notifications);

    /// <summary>The dashboard of a workspace without printers, which shows its empty state.</summary>
    public static DashboardsViewModel EmptyDashboard =>
        new(Client, new DesignOctaGridClient { HasPrinters = false }, State, PrinterCommands, Images, Settings, Notifications);

    public static MainViewModel Main => new(
        Client, Client, LibraryClient, Settings, State, Notifications,
        Dashboards, Printers, Library, History, Agents, Workspaces, SettingsPage);

    public static LibraryViewModel Library => new(LibraryClient, State, Images, Notifications);

    public static PrintHistoryViewModel History => new(HistoryClient, State, Images, printers: Client);

    public static PrinterPageViewModel PrinterPage
    {
        get
        {
            var printer = PrintingIdex();
            return new(
                new PrinterDashboardCardViewModel(printer, PrinterCommands, Images),
                () => { },
                Settings,
                Notifications,
                History.ForPrinter(printer.Id, printer.Name));
        }
    }

    /// <summary>A printer with two heads printing on the first while the second preheats.</summary>
    public static PrinterStatusWidget PrintingIdex()
    {
        var printer = new PrinterStatusWidget
        {
            Id = Guid.NewGuid(),
            Name = "IDEX",
            PrintFileName = "benchy.gcode",
            Progress = 0.42,
            CurrentLayer = 84,
            TotalLayerCount = 200,
            State = UniversalPrinterState.Printing,
        };
        printer.ShowTemperatures(MainTemperatures.Of(new PrinterTelemetry(printer.Id)
        {
            Tools = [new PrinterTool("t0", 0) { IsActive = true }, new PrinterTool("t1", 1)],
            Temperatures =
            [
                new TemperatureSensor("t0", TemperatureRole.Nozzle, 215.3) { Target = 215, ToolId = "t0" },
                new TemperatureSensor("t1", TemperatureRole.Nozzle, 150.2) { Target = 150, ToolId = "t1" },
                new TemperatureSensor(TemperatureSensorIds.Bed, TemperatureRole.Bed, 59.8) { Target = 60 },
            ],
        }));
        var now = DateTimeOffset.Now;
        printer.SetConditions(
        [
            new PrinterCondition("filament.low", PrinterSeverity.Warning, "Filament is running low.") { Since = now.AddMinutes(-12) },
            new PrinterCondition("fan.stopped", PrinterSeverity.Error, "The part cooling fan has stopped.") { Since = now.AddMinutes(-5) },
            new PrinterCondition("firmware.update", PrinterSeverity.Info, "A firmware update is available.") { Since = now.AddMinutes(-1) },
        ]);
        return printer;
    }

    public static PrinterListViewModel Printers => new(Client, Notifications, State, PrinterCommands);

    public static SettingsViewModel SettingsPage => new(
        Settings, State, Updates, extensionsClient: Extensions, notifications: Notifications, agentDirectory: new AgentDirectory(Client, Client));

    public static WorkspaceListViewModel Workspaces => new(Client, State);
}
