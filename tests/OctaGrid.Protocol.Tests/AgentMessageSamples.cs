using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Notifications;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Extensions;
using OctaGrid.Protocol.Messaging;

using OctaGrid.Protocol.Printers;

namespace OctaGrid.Protocol.Tests;

/// <summary>
/// One filled-in instance of every agent message. A test checks that no message type is missing here, so a
/// new message cannot be added without also being serialized in the tests.
/// </summary>
internal static class AgentMessageSamples
{
    internal static readonly string ConfirmationRevision = "v1:" + new string('A', 64);

    private static readonly Guid PrinterId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid UploadId = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly Guid DownloadId = Guid.Parse("00000000-0000-0000-0000-0000000000d4");
    private static readonly Guid StreamId = Guid.Parse("00000000-0000-0000-0000-0000000000c3");
    private static readonly DateTimeOffset At = new(2026, 11, 12, 10, 30, 0, TimeSpan.Zero);

    private static readonly ConnectorDescriptor Connector = new(
        "acme.printer",
        "Acme printer",
        "1.2.0",
        "Acme",
        ConnectorCapabilities.PrintControl | ConnectorCapabilities.Files,
        [new SettingField("url", "Address", SettingFieldType.Url) { EncryptedSchemes = ["https"] }, new SettingField("apiKey", "API key", Required: false, Secret: true)]);

    private static UserPrinterAction PreheatAction { get; } =
        new(Guid.Parse("0193c0de-0000-7000-8000-000000000001"), "Preheat", "M140 S{bed}\nM104 S{nozzle}\nM106 S{material.fan}", PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
        {
            Description = "Heats the bed and the nozzle.",
            Icon = "fire",
            Parameters =
            [
                new SettingField("bed", "Bed", SettingFieldType.Number, DefaultValue: "60") { Minimum = 0, Maximum = 110 },
                new SettingField("nozzle", "Nozzle", SettingFieldType.Choice, DefaultValue: "200", Choices: ["200", "240"]),
                new SettingField("material", "Material", SettingFieldType.Choice, DefaultValue: "PLA", Choices: ["PLA", "PETG"]),
            ],
            ChoiceValues =
            [
                new UserPrinterActionChoice("material", "PLA", new Dictionary<string, double> { ["fan"] = 255 }),
                new UserPrinterActionChoice("material", "PETG", new Dictionary<string, double> { ["fan"] = 128 }),
            ],
        };

    public static IReadOnlyList<AgentRequest> Requests { get; } =
    [
        new StartPrintRequest(PrinterId, "benchy.gcode")
        {
            Choices = new PrintStartChoices(2, new Dictionary<string, string> { ["timelapse"] = "true" })
            {
                ShownFilaments = [new PlateFilament("PLA", "FFFFFF", "AMS A1") { Warning = "The colour does not match.", Number = 2, ToolId = "extruder0", SpoolId = "ams:0", SpoolColor = "161616" }],
                Spools = new Dictionary<int, SpoolChoice> { [2] = new("ams:3", "PLA", "FF0000") },
            },
        },
        new GetPrintStartPlanRequest(PrinterId, "benchy.gcode.3mf"),
        new HomePrinterRequest(PrinterId),
        new MovePrinterRequest(PrinterId, MotionAxis.Z, -0.1),
        new SetTemperatureRequest(PrinterId, "extruder1", 220),
        new ExtrudeFilamentRequest(PrinterId, "extruder1", -10),
        new EditFilamentRequest(PrinterId, new FilamentEdit("ams:2", "PETG", "161616", "PLA", "F72323")),
        new PausePrintRequest(PrinterId),
        new ResumePrintRequest(PrinterId),
        new StopPrintRequest(PrinterId),
        new ListPrinterFilesRequest(PrinterId),
        new GetPrinterFileDetailsRequest(PrinterId, ["benchy.gcode.3mf", "cube.gcode.3mf"]),
        new GetPrinterCameraRequest(PrinterId),
        new GetCameraFrameRequest(PrinterId, 41),
        new GetPrintThumbnailRequest(PrinterId, "benchy.gcode"),
        new GetPrintJobDetailsRequest(PrinterId, "benchy.gcode.3mf", 2),
        new GetPrintJobPictureRequest(PrinterId, "benchy.gcode", new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero)),
        new DeletePrinterFileRequest(PrinterId, "benchy.gcode"),
        new StorePrinterFileRequest(PrinterId, UploadId, "benchy.gcode") { Overwrite = true },
        new FindPrinterFileRequest(PrinterId, "benchy.gcode"),
        new GetPrinterConsoleRequest(PrinterId, 41, 200),
        new SendConsoleCommandRequest(PrinterId, "M105"),
        new GetPrinterEventsRequest(PrinterId, null, 100),
        new ApplyPrinterProfilesRequest(
            [new PrinterProfile(PrinterId, "acme.printer", new Dictionary<string, string> { ["url"] = "10.0.0.5", ["apiKey"] = "k" })])
        {
            DisabledPrinterIds = [Guid.Parse("7d1c4f5e-2b8a-4c3d-9e6f-0a1b2c3d4e5f")],
            ActionSettings = new Dictionary<Guid, PrinterActionSettings>
            {
                [PrinterId] = new()
                {
                    UserActions = [PreheatAction],
                    Overrides =
                    [
                        new PrinterActionOverride("macro:PURGE")
                        {
                            Name = "Purge", Icon = "drop", Color = "3FB68B", Danger = PrinterActionDanger.Low,
                            AvailableStates = [UniversalPrinterState.Idle, UniversalPrinterState.Paused],
                            Revision = "3f9a0c21d4e5b678",
                        },
                    ],
                    Order = ["macro:PURGE", "light"],
                },
            },
        },
        new TestConnectionRequest("acme.printer", new Dictionary<string, string> { ["url"] = "10.0.0.5" }) { PrinterId = PrinterId },
        new GetConnectorsRequest(),
        new DiscoverPrintersRequest(),
        new TrustPrinterIdentityRequest(PrinterId, "AB12"),
        new GetExtensionsRequest(),
        new SetExtensionEnabledRequest("acme.printer", false),
        new InstallExtensionRequest(UploadId),
        new ApproveExtensionRequest("acme.printer"),
        new UninstallExtensionRequest("acme.printer"),
        new GetDeveloperFolderRequest(),
        new SetDeveloperFolderRequest("/home/dev/ext"),
        new ReloadDeveloperExtensionsRequest(),
        new BeginUploadRequest(1024, ChunksInFlight: 8),
        new UploadChunkRequest(UploadId, 0, [1, 2, 3]),
        new AbortUploadRequest(UploadId),
        new CancelRequest(UploadId),
        new DownloadPrinterFileRequest(PrinterId, "benchy.gcode.3mf"),
        new DownloadChunkRequest(DownloadId, 3),
        new AbortDownloadRequest(DownloadId),
        new GetPrinterBackfillRequest([new PrinterBackfillQuery(PrinterId, At), new PrinterBackfillQuery(Guid.Empty, null)]),
        new SetWatchedPrintersRequest([PrinterId]) { ConsolePrinterIds = [PrinterId] },
        new GetPrinterActionsRequest(PrinterId),
        new RunConfirmedPrinterActionRequest(
            PrinterId,
            new PrinterActionRun("light", new Dictionary<string, string>(), false) { ConfirmedRevision = ConfirmationRevision },
            PrinterActionDanger.Low)
        {
            RequestedBy = "Local user",
        },
    ];

    public static IReadOnlyList<AgentReply> Replies { get; } =
    [
        new AgentAck(),
        new PrinterFilesReply([new PrintMetadata("benchy.gcode", 2048, "PLA", 0.4, 3600, new DateTimeOffset(2026, 11, 6, 8, 25, 0, TimeSpan.Zero), 12.5)]),
        new PrinterFileReply(new PrintMetadata("benchy.gcode", 2048, null, null, null)),
        new PrinterCameraReply(new PrinterCamera { Rotation = 90, FlipHorizontal = true }),
        new CameraFrameReply(42, [0xFF, 0xD8, 1]),
        new PrintThumbnailReply(new PrintThumbnail("image/png", [9, 8, 7])),
        new PrinterConsoleReply(new ConsolePage([new ConsoleLine(42, At, "ok")], 42, false, StreamId)),
        new PrinterEventsReply(
            new PrinterEventPage([new PrinterEvent(7, At, PrinterSeverity.Warning, "connection.failed", "No answer")], 7, true, StreamId)),
        new ConnectionTestReply(ConnectionTestResult.Fail("Timed out")),
        new ConnectorsReply([Connector]),
        new DiscoveredPrintersReply(
        [
            new DiscoveredPrinter("acme.printer", "Workshop", "10.0.0.5", "X-200", new Dictionary<string, string> { ["url"] = "10.0.0.5", ["serial"] = "A1B2" }),
        ]),
        new ExtensionsReply(
        [
            new ExtensionInfo(
                "acme.printer", "Acme printer", "1.2.0", "Acme", "connector", ExtensionSource.UserFolder, ExtensionState.Loaded,
                null, ConnectorCapabilities.Files, CanUninstall: true, ActivePrinters: 2, Permissions: ["network"]),
        ]),
        new ExtensionChangeReply(ExtensionInstallResult.Ok("acme.printer", "Installed")),
        new DeveloperFolderReply(null),
        new UploadStartedReply(UploadId, 65536, ChunksInFlight: 8),
        new DownloadStartedReply(DownloadId, 1_048_576, ChunkSize: 65536, ChunksInFlight: 8),
        new DownloadChunkReply([1, 2, 3]),
        new PrinterActionsReply(
        [
            new PrinterActionDescriptor("light", "Chamber light", PrinterActionKind.Toggle, PrinterActionDanger.Low, Enum.GetValues<UniversalPrinterState>())
            {
                Icon = PrinterActionIcons.Light,
                ConfirmationRevision = ConfirmationRevision,
                IsOn = true,
                IsPinnedByDefault = true,
            },
            new PrinterActionDescriptor("PURGE", "Purge", PrinterActionKind.Button, PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
            {
                Description = "Purges the nozzle.",
                Color = "FF8800",
                Revision = "3f9a0c21d4e5b678",
                Parameters = [new SettingField("length", "Length (mm)", SettingFieldType.Number, DefaultValue: "30") { Minimum = 1, Maximum = 100 }],
                Source = PrinterActionSource.Discovered,
            },
        ]) { IsComplete = true },
        new PrinterBackfillReply(
        [
            new PrinterBackfill(
                PrinterId,
                new PrinterTelemetry(PrinterId) {
                    State = UniversalPrinterState.Idle,
                    Temperatures = [new TemperatureSensor(TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, 24.5) { Target = 0 }],
                },
                [new TelemetrySample(At, [new TelemetryReading(TemperatureSensorIds.Nozzle, 24.5, 0)])]),
        ]),
        new PrintJobDetailsReply(new PrintJobDetails("benchy.gcode.3mf", 2048, new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero))
        {
            EstimatedTimeSeconds = 3600,
            FilamentWeightGrams = 12.5,
            FilamentLengthMm = 4100,
            MaterialType = "PLA, PETG",
            Colors = ["FF0000", "00FF00"],
        }),
        new PrintStartPlanReply(new PrintStartPlan(
            "benchy.gcode.3mf",
            [
                new PrintPlate(1, "Benchy", 3600, 12.5, [new PlateFilament("PLA", "FFFFFF", "AMS A1")], new PrintThumbnail("image/png", [1, 2])),
                new PrintPlate(2, Filaments: [new PlateFilament("PETG", "000000")], Problem: "No loaded spool matches PETG #000000.") { NeedsSpools = true },
            ],
            [new SettingField("timelapse", "Timelapse", SettingFieldType.Boolean, Required: false, DefaultValue: "false")]) { SpoolNotice = "OctaGrid cannot print from an AMS HT yet." }),
    ];

    public static IReadOnlyList<AgentNotification> Notifications { get; } =
    [
        new PrinterTelemetryReported(new PrinterTelemetry(PrinterId)
        {
            State = UniversalPrinterState.Printing,
            Tools =
            [
                new PrinterTool("extruder", 0) { Name = "Left", IsActive = true, NozzleDiameter = 0.4 },
                new PrinterTool("extruder1", 1),
            ],
            Temperatures =
            [
                new TemperatureSensor("extruder", TemperatureRole.Nozzle, 210.5) { Target = 210, ToolId = "extruder" },
                new TemperatureSensor("extruder1", TemperatureRole.Nozzle, null) { Target = 0, ToolId = "extruder1" },
                new TemperatureSensor(TemperatureSensorIds.Bed, TemperatureRole.Bed, 60.1),
                new TemperatureSensor("temperature_sensor mcu_temp", TemperatureRole.Board, 41.2) { Name = "MCU" },
            ],
            Spools =
            [
                new PrinterSpool("ams:0", "PLA", "FFFFFF") { Label = "AMS A1", ToolIds = ["extruder"] },
                new PrinterSpool("holder:254", "PETG") { Label = "External spool", IsExternal = true },
            ],
            Conditions = [new PrinterCondition("filament.low", PrinterSeverity.Warning, "Filament is running low") { Since = At, IdentityToTrust = "AB12" }],
            PrintStatus = new PrintStatus
            {
                FileName = "benchy.gcode",
                Progress = 0.42,
                PrintDuration = TimeSpan.FromHours(25),
                TotalDuration = TimeSpan.FromHours(26),
            },
        }, new TelemetrySample(At, [
            new TelemetryReading("extruder", 210.5, 210),
            new TelemetryReading(TemperatureSensorIds.Bed, 60.1, null),
            new TelemetryReading("temperature_sensor mcu_temp", 41.2, null),
        ])),
        new PrinterEventRecorded(PrinterId, StreamId, new PrinterEvent(8, At, PrinterSeverity.Warning, "state.changed", "State changed to Failed.") { State = UniversalPrinterState.Failed }),
        new PrinterConsoleLineRecorded(PrinterId, StreamId, new ConsoleLine(43, At, "T:210.5 /210.0")),
        new ConnectorsChanged([Connector]),
        new PrinterActionsChanged(PrinterId),
        new PrinterActionsOffered(PrinterId, ["macro:HOME_LAZY", "macro:PURGE"]),
        new PrinterStateChanged(PrinterId, UniversalPrinterState.Printing, UniversalPrinterState.Failed, "benchy.gcode", At)
        {
            Print = new PrintSummary
            {
                PrintDuration = TimeSpan.FromMinutes(88),
                TotalDuration = TimeSpan.FromMinutes(95),
                Progress = 0.62,
                CurrentLayer = 74,
                LayersCount = 120,
                FilamentUsedMm = 2610,
                FailureMessage = "Heater extruder not heating at expected rate",
            },
        },
    ];
}
