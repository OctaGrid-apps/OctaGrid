using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Models;

public sealed record ClientSettings
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ClientMode Mode { get; init; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ElementTheme ElementTheme { get; init; } = ElementTheme.Default;

    /// <summary>Show the OS transparency effect (Mica) behind the window. Ignored where the platform has none.</summary>
    public bool TransparencyEffects { get; init; } = true;

    public string? ServerUrl { get; init; }
    public bool AskToSelectClientMode { get; init; }
    public bool IsSafetyDisclaimerAccepted { get; init; }
    public Guid? DefaultWorkspace { get; init; }

    /// <summary>Printer state the dashboard is filtered by; null shows every state.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public UniversalPrinterState? DashboardStatusFilter { get; init; }

    /// <summary>Id of the connector the dashboard is filtered by; null shows printers of every connector.</summary>
    public string? DashboardConnectorFilter { get; init; }

    /// <summary>How the dashboard shows the printers. Null until the user chooses: cards, or places once there are some.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DashboardViewKind? DashboardView { get; init; }

    /// <summary>The order of the dashboard's cards.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DashboardSortOrder DashboardSort { get; init; }

    /// <summary>How much each printer shows in the Places view. Null until the user chooses: it follows the number of printers.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PlaceTileSize? PlaceTileSize { get; init; }

    /// <summary>The user hid the dashboard's panel of printers that need attention; a button at the top lists them instead.</summary>
    public bool IsAttentionPanelHidden { get; init; }

    /// <summary>
    /// The order printer files were last listed in, on the printer page and in the file picker; the same for every
    /// printer. Null lists the newest first, as the printers do.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FileSortOrder? FileSortOrder { get; init; }

    /// <summary>
    /// Reading keys of nozzles and beds (such as "bed") the user hid from the temperature chart; the same for every printer.
    /// </summary>
    public IReadOnlyList<string> HiddenChartSeries { get; init; } = [];

    /// <summary>
    /// Reading keys of other sensors (such as "temperature_sensor mcu_temp") the user turned on in the temperature chart,
    /// which leaves them out until then; the same for every printer.
    /// </summary>
    public IReadOnlyList<string> ShownChartSeries { get; init; } = [];

    /// <summary>The printers whose camera the user turned on. The camera of every other printer is off.</summary>
    public IReadOnlyList<Guid> EnabledCameras { get; init; } = [];

    /// <summary>
    /// Shows controls that can interrupt a print or change how a printer behaves, such as sending G-code commands. Off
    /// until the user turns it on in Settings, and it stays on across restarts.
    /// </summary>
    public bool IsExpertMode { get; init; }

    /// <summary>
    /// Offers the tools for extension authors and troubleshooting: the developer folder and Debug logging. Off until the
    /// user turns it on in Settings. The agent of this app loads developer extensions only while it is on.
    /// </summary>
    public bool IsDeveloperMode { get; init; }

    /// <summary>Writes Debug messages to the log. Takes effect only while <see cref="IsDeveloperMode" /> is on.</summary>
    public bool IsDebugLogging { get; init; }

    /// <summary>Folder developer extensions are loaded from; null when none is set.</summary>
    public string? DeveloperExtensionsFolder { get; init; }

    /// <summary>
    /// The agent the developer folder was set for; the folder is on that agent's machine. Null when no folder is set,
    /// or when it was set before agents were told apart (then the only agent is used).
    /// </summary>
    public Guid? DeveloperExtensionsAgentId { get; init; }

    /// <summary>
    /// Whether updates include pre-release versions. Null until the user chooses in Settings: then a pre-release install
    /// receives pre-releases and a stable install does not (see <see cref="ReceivesPreReleaseUpdates" />).
    /// </summary>
    public bool? ReceivePreReleaseUpdates { get; init; }

    /// <summary>
    /// When on, closing the main window hides it and OctaGrid keeps running in the notification area, monitoring
    /// printers; Exit in the tray icon's menu quits. When off, closing the window quits.
    /// </summary>
    public bool CloseToTray { get; init; } = true;

    /// <summary>
    /// Whether the one-time notification "OctaGrid is still running" was shown, the first time the window was hidden to
    /// the tray.
    /// </summary>
    public bool TrayNoticeShown { get; init; }

    /// <summary>
    /// Start OctaGrid when the user signs in to Windows, hidden in the tray (minimized when <see cref="CloseToTray" />
    /// is off). When the user or a policy turned this off in Windows, Windows' setting wins.
    /// </summary>
    public bool LaunchAtStartup { get; init; } = true;

    /// <summary>Takes files that slicers on this computer upload. Off until the user turns it on in Settings.</summary>
    public bool ReceiveSlicerFiles { get; init; }

    /// <summary>The port slicers upload to.</summary>
    public int SlicerPort { get; init; } = 5058;

    /// <summary>The API key slicers have to send, encrypted by the host; null until the first one is made.</summary>
    public string? ProtectedSlicerApiKey { get; init; }

    /// <summary>
    /// When the last update check found the app up to date; null before one did, or after a check found an update (so
    /// the next start checks again and offers it). Automatic checks wait <c>UpdateChecks.Interval</c> after it, also
    /// across restarts.
    /// </summary>
    public DateTimeOffset? LastUpToDateCheck { get; init; }

    /// <summary>The user's choice about pre-release updates, or, before they choose, whether the installed version is one.</summary>
    public bool ReceivesPreReleaseUpdates(bool preReleaseInstalled) => ReceivePreReleaseUpdates ?? preReleaseInstalled;
}
