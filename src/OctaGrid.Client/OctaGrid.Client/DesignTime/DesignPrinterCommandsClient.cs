using System.Runtime.CompilerServices;
using OctaGrid.Client.Contracts;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Messaging;

using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.DesignTime;

/// <summary>Agent commands that do nothing, for the designer and for tests.</summary>
internal sealed class DesignPrinterCommandsClient : IPrinterCommandsClient
{
    private static readonly Guid DesignHistoryId = Guid.NewGuid();

    public Task DeleteFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task<Stream> OpenFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
        Task.FromResult<Stream>(new MemoryStream());

    public Task<PrinterCamera?> GetCameraAsync(Guid printerId, CancellationToken cancellationToken) =>
        Task.FromResult<PrinterCamera?>(new PrinterCamera());

    public async IAsyncEnumerable<byte[]> WatchCameraAsync(Guid printerId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        yield break;
    }

    public Task<ConsolePage> GetPrinterConsoleAsync(Guid printerId, long? afterSequence, int limit, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.Now;
        ConsoleLine[] lines =
        [
            new(1, now.AddSeconds(-12), "ok"),
            new(2, now.AddSeconds(-8), "T:215.3 /215.0 B:59.8 /60.0"),
            new(3, now.AddSeconds(-4), "// Klipper state: Ready"),
        ];
        return Task.FromResult(new ConsolePage(lines.Where(l => l.Sequence > (afterSequence ?? 0)).ToList(), 3, false, DesignHistoryId));
    }

    public Task<PrinterEventPage> GetPrinterEventsAsync(Guid printerId, long? afterSequence, int limit, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.Now;
        PrinterEvent[] events =
        [
            new(1, now.AddMinutes(-42), PrinterSeverity.Info, "state.changed", "State changed to Printing."),
            new(2, now.AddMinutes(-12), PrinterSeverity.Warning, "filament.low", "Filament is running low."),
            new(3, now.AddMinutes(-3), PrinterSeverity.Info, "filament.low", "Resolved: Filament is running low."),
            new(4, now.AddMinutes(-1), PrinterSeverity.Error, "fan.stopped", "The part cooling fan has stopped.")
        ];
        return Task.FromResult(new PrinterEventPage(events.Where(e => e.Sequence > (afterSequence ?? 0)).ToList(), 4, false, DesignHistoryId));
    }

    public Task<IReadOnlyList<PrintMetadata>> GetPrinterFilesAsync(Guid printerId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PrintMetadata>>([]);

    public Task<IReadOnlyList<PrintMetadata>> GetPrinterFileDetailsAsync(Guid printerId, IReadOnlyList<string> fileNames, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PrintMetadata>>([]);

    public Task<PrintThumbnail?> GetThumbnailAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
                Task.FromResult<PrintThumbnail?>(null);

    public Task HomePrinterAsync(Guid printerId, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task MovePrinterAsync(Guid printerId, MotionAxis axis, double distanceMm, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task SetTemperatureAsync(Guid printerId, string sensorId, int celsius, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task ExtrudeFilamentAsync(Guid printerId, string sensorId, int distanceMm, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task EditFilamentAsync(Guid printerId, FilamentEdit edit, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task PausePrintJobAsync(Guid printerId, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task TrustPrinterIdentityAsync(Guid printerId, string identity, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task ResumePrintJobAsync(Guid printerId, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task SendConsoleCommandAsync(Guid printerId, string command, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public async Task<OfferedPrinterActions> GetPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken) =>
        new(
        [
            new("light", "Chamber light", PrinterActionKind.Toggle, PrinterActionDanger.Low, Enum.GetValues<UniversalPrinterState>())
            {
                Icon = PrinterActionIcons.Light,
                IsOn = true,
            },
            new("PURGE_LINE", "Purge line", PrinterActionKind.Button, PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
            {
                Description = "Draws a purge line at the front of the bed.",
                Icon = PrinterActionIcons.Macro,
                Source = PrinterActionSource.Discovered,
            },
        ],
        await GetPrinterActionPreferencesAsync(printerId, cancellationToken));

    public Task<PrinterActionPreferences> GetPrinterActionPreferencesAsync(Guid printerId, CancellationToken cancellationToken) =>
        Task.FromResult(new PrinterActionPreferences(new PrinterActionPins { PrinterVersion = 1, Pinned = ["light"] }, [], []));

    public Task RunPrinterActionAsync(Guid printerId, PrinterActionRun run, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task<IReadOnlyList<UserPrinterAction>> GetUserPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<UserPrinterAction>>(
        [
            new UserPrinterAction(Guid.NewGuid(), "Preheat PLA", "M140 S{bed}\nM104 S200", PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
            {
                Icon = "fire",
                Parameters = [new SettingField("bed", "Bed", SettingFieldType.Number, DefaultValue: "60") { Minimum = 0, Maximum = 110 }],
            },
        ]);

    public Task<UserPrinterAction> SaveUserPrinterActionAsync(Guid printerId, UserPrinterAction action, CancellationToken cancellationToken) =>
        Task.FromResult(action.Id == Guid.Empty ? action with { Id = Guid.NewGuid() } : action);

    public Task DeleteUserPrinterActionAsync(Guid printerId, Guid actionId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SetPrinterActionHiddenAsync(Guid printerId, string actionId, bool hidden, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SetPinnedPrinterActionsAsync(Guid printerId, PrinterActionPins pins, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SavePrinterActionOverrideAsync(Guid printerId, PrinterActionOverride change, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task ResetPrinterActionOverrideAsync(Guid printerId, string actionId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SetPrinterActionOrderAsync(Guid printerId, IReadOnlyList<string> actionIds, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<MissingPrinterActions> GetMissingPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken) =>
        Task.FromResult(new MissingPrinterActions(0, []));

    public Task ClearMissingPrinterActionsAsync(Guid printerId, IReadOnlyList<string> actionIds, long printerVersion, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<PrintStartPlan?> GetPrintStartPlanAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
        Task.FromResult<PrintStartPlan?>(DesignPlan(fileName));

    /// <summary>A file with two plates, one of which cannot start, and the Bambu start options.</summary>
    public static PrintStartPlan DesignPlan(string fileName) => new(
        fileName,
        [
            new PrintPlate(1, "Benchy", 2460, 15.3,
            [
                new PlateFilament("PLA", "FFFFFF", "AMS A1") { Number = 1, SpoolId = "ams:0" },
                new PlateFilament("PLA", "D32F2F", "AMS A3") { Number = 2, SpoolId = "ams:2" },
            ]),
            new PrintPlate(2, null, 5400, 41.0, [new PlateFilament("PETG", "000000") { Number = 1 }], Problem: "No loaded spool matches PETG #000000.") { NeedsSpools = true },
        ],
        [
            new SettingField("bed_levelling", "Bed levelling", SettingFieldType.Boolean, Required: false, DefaultValue: "true"),
            new SettingField("flow_cali", "Flow calibration", SettingFieldType.Boolean, Required: false, DefaultValue: "true"),
            new SettingField("timelapse", "Timelapse", SettingFieldType.Boolean, Required: false, DefaultValue: "false"),
        ]);

    /// <summary>The loaded spools the design plan is matched to.</summary>
    public static IReadOnlyList<PrinterSpool> DesignSpools { get; } =
    [
        new("ams:0", "PLA", "FFFFFF") { Label = "AMS A1" },
        new("ams:1", "PETG", "161616") { Label = "AMS A2" },
        new("ams:2", "PLA", "D32F2F") { Label = "AMS A3" },
        new("holder:254", "PLA") { Label = "External spool", IsExternal = true },
    ];

    public Task StartPrintJobAsync(Guid printerId, string fileName, PrintStartChoices? choices, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task StopPrintJobAsync(Guid printerId, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task<IReadOnlyList<ConnectorDescriptor>> GetConnectorsAsync(Guid agentId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ConnectorDescriptor>>([]);

    public Task<IReadOnlyList<AgentConnectorsResponse>> GetWorkspaceConnectorsAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AgentConnectorsResponse>>([new AgentConnectorsResponse(DesignOctaGridClient.DesignAgentId, [])]);

    public Task<ConnectionTestResult> TestConnectionAsync(Guid workspaceId, string connectorId, IReadOnlyDictionary<string, string> settings, Guid? printerId, Guid? agentId, CancellationToken cancellationToken) =>
        Task.FromResult(new ConnectionTestResult(true, null));

    public Task<IReadOnlyList<DiscoveredPrinter>> DiscoverPrintersAsync(Guid workspaceId, Guid? agentId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DiscoveredPrinter>>(
        [
            new DiscoveredPrinter("octagrid.bambu-mqtt", "Workshop H2D", "192.168.1.115", "O1D",
                new Dictionary<string, string> { ["url"] = "192.168.1.115", ["serialNumber"] = "0948DB5C0700060" }),
            new DiscoveredPrinter("octagrid.bambu-mqtt", "3DP-22E-748", "192.168.1.102", "N7",
                new Dictionary<string, string> { ["url"] = "192.168.1.102", ["serialNumber"] = "22E8BJ620700748" }),
        ]);

    public Task UploadFileAsync(Guid printerId, Stream stream, string fileName, bool overwrite, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
