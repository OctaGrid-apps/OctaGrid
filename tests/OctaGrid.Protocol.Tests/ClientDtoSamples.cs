using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Extensions;
using OctaGrid.Protocol.Library;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Places;
using OctaGrid.Protocol.Printers;
using OctaGrid.Protocol.PrintHistory;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Protocol.Tests;

/// <summary>
/// One filled-in instance of every request, response and message between client and backend (the types of
/// <c>OctaGrid.Protocol</c> outside the agent link). A test checks that none is missing, so a new one cannot be added
/// without also being serialized in the tests. Optional values are set, so a value that is lost on the way shows.
/// </summary>
internal static class ClientDtoSamples
{
    private static readonly Guid Id = Guid.Parse("00000000-0000-0000-0000-0000000000d1");
    private static readonly Guid OtherId = Guid.Parse("00000000-0000-0000-0000-0000000000d2");
    private static readonly DateTimeOffset At = new(2026, 11, 12, 10, 30, 0, TimeSpan.Zero);

    public static IReadOnlyList<object> All { get; } =
    [
        new CreateAgentRequest("Workshop"),
        new UpdateAgentRequest("Garage"),
        new AgentResponse(Id, "Workshop", AgentLifecycleState.Active, "og_ab12", 4) { Connection = AgentConnectionState.Online },
        new CreatePlaceRequest("Shelves", PlaceKind.Rack, [3, 2]),
        new UpdatePlaceRequest("Shelves 2", [new PlaceRowRequest(Id, 3), new PlaceRowRequest(null, 2)], Version: 4),
        new PlaceRowRequest(Id, 3),
        new PlaceResponse(Id, "Shelves", PlaceKind.Rack, [new PlaceRowResponse(OtherId, 3)], [new PlacedPrinterResponse(Id, OtherId, 2)], 4),
        new PlaceRowResponse(Id, 3),
        new PlacedPrinterResponse(Id, OtherId, 2),
        new PlacePrinterRequest(Id, OtherId, 2, OccupantId: Id),
        new ExtensionInfo(
            "acme.printer", "Acme printer", "1.2.0", "Acme", "connector", ExtensionSource.UserFolder, ExtensionState.Loaded,
            "Loaded.", ConnectorCapabilities.PrintControl | ConnectorCapabilities.Files, CanUninstall: true, ActivePrinters: 2,
            Permissions: ["network"], ProjectUrl: "https://example.com/acme"),
        ExtensionInstallResult.Ok("acme.printer", "Installed."),
        new LibraryFolderResponse(Id, OtherId, "Benchies"),
        new LibraryFileResponse(Id, OtherId, "benchy.gcode.3mf", LibraryFileFormat.SlicedThreeMf, 1024, At, 3)
        {
            MaterialType = "PLA",
            NozzleDiameter = 0.4,
            EstimatedTimeSeconds = 3600,
            FilamentWeightGrams = 12.5,
            Plates = [new PrintPlate(1, "Benchy", 3600, 12.5, [new PlateFilament("PLA", "FFFFFF", "AMS A1")])],
            HasThumbnail = true,
        },
        new LibraryResponse(
            Id,
            [new LibraryFolderResponse(Id, null, "Library")],
            [new LibraryFileResponse(OtherId, Id, "cube.gcode", LibraryFileFormat.Gcode, 10, At, 1)],
            TotalBytes: 10),
        new AgentConnectorsChanged(Id),
        new AgentConnectorsResponse(Id, [new ConnectorDescriptor("acme.printer", "Acme", "1.0.0", "Acme", ConnectorCapabilities.Console, [new SettingField("key", "Key", Secret: true)])]),
        new ConsoleLine(42, At, "ok"),
        new ConsolePage([new ConsoleLine(42, At, "ok")], 42, Truncated: true, OtherId),
        new EntityChanged(EntityTypes.PrintJob, Id, 7, ChangeKind.Upserted, OtherId) { PrinterId = OtherId },
        new PrinterBackfill(
            Id,
            new PrinterTelemetry(Id) {
                State = UniversalPrinterState.Printing,
                Temperatures = [new TemperatureSensor(TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, 210)],
            },
            [new TelemetrySample(At, [new TelemetryReading(TemperatureSensorIds.Bed, 60, 60)])]),
        new PrinterEvent(7, At, PrinterSeverity.Warning, "connection.failed", "No answer"),
        new PrinterEventPage([new PrinterEvent(7, At, PrinterSeverity.Warning, "connection.failed", "No answer")], 7, false, OtherId),
        new TelemetrySample(At, [new TelemetryReading(TemperatureSensorIds.Nozzle, 24.5, null)]),
        new TelemetryReading(TemperatureSensorIds.Nozzle, 210, 215),
        new CreatePrinterRequest(
            "X1C", "bambulab", new Dictionary<string, string> { ["host"] = "10.0.0.5" },
            new Dictionary<string, string> { ["accessCode"] = "12345678" }, Enabled: false, AgentId: Id),
        new UpdatePrinterRequest("X1C", "bambulab", new Dictionary<string, string> { ["host"] = "10.0.0.6" }, null, Version: 4, Enabled: false),
        new UpdatePrinterIdentityRequest("X1C Carbon"),
        new PrinterProfilesFile(
            PrinterProfilesFile.FormatName,
            PrinterProfilesFile.CurrentVersion,
            At,
            [new PrinterProfileEntry("X1C", "bambulab", new Dictionary<string, string> { ["host"] = "10.0.0.5" }, new Dictionary<string, string> { ["accessCode"] = "12345678" }, Enabled: false, Actions: [new UserPrinterAction(Guid.Empty, "Home", "G28", PrinterActionDanger.Medium, [UniversalPrinterState.Idle])])]),
        new PrinterProfileEntry("Voron", "octagrid.moonraker", new Dictionary<string, string> { ["url"] = "http://10.0.0.7" }),
        new ExportPrinterProfilesRequest([Id, OtherId], IncludeSecrets: true, IncludeActions: true),
        new ImportPrinterProfilesRequest([new PrinterProfileEntry("X1C", "bambulab", new Dictionary<string, string> { ["host"] = "10.0.0.5" })], AgentId: Id),
        new GetPrintersQuery(Enabled: true),
        new GetPrintHistoryQuery
        {
            PrinterIds = [Id],
            MaterialTypes = ["PLA", "PLA, PETG"],
            Outcomes = [PrintOutcome.Failed, PrintOutcome.Unknown],
            From = At,
            To = At.AddDays(7),
            Cursor = "638680734000000000.000000000000000000000000000000d1",
            Limit = 20,
        },
        new PrintHistoryPage(
            [
                new PrintJobResponse(Id, OtherId, "Voron", "part.gcode", At, At.AddHours(2), PrintOutcome.Failed)
                {
                    StartObserved = true,
                    EndObserved = true,
                    PrintDuration = TimeSpan.FromMinutes(110),
                    PausedFor = TimeSpan.FromMinutes(10),
                    Progress = 0.6,
                    CurrentLayer = 120,
                    LayersCount = 200,
                    FilamentUsedMm = 4210.5,
                    FailureMessage = "Nozzle clog",
                    PictureId = Id,
                    PrinterFileName = "part.gcode.3mf",
                    MaterialType = "PLA, PETG",
                    Colors = ["FF0000", "00FF7F"],
                    PlannedDuration = TimeSpan.FromHours(2),
                    PlannedFilamentGrams = 21.4,
                    FilamentUsedGrams = 12.84,
                    FilamentUsedEstimated = true,
                    StartedByOctaGrid = true,
                    StartedPlate = 2,
                    StartOptions = new Dictionary<string, string> { ["bed_leveling"] = "false" },
                    LibraryFileId = OtherId,
                    LibraryFileSha256 = new string('a', 64),
                },
                new PrintJobResponse(OtherId, null, "Old printer", null, At, null, null) { StartedAtFromElapsed = true },
            ],
            NextCursor: "638680734000000000.000000000000000000000000000000d2"),
        new PrintJobResponse(Id, OtherId, "Voron", "cube.gcode", At, At.AddHours(1), PrintOutcome.Completed) { EndObserved = true },
        new PrintRepeatPlan(Id, OtherId, PrintRepeatSource.SameContentInLibrary)
        {
            FileName = "cube.gcode",
            LibraryFileId = OtherId,
            ReplacesPrinterFile = true,
            Choices = new PrintStartChoices(2, new Dictionary<string, string> { ["timelapse"] = "true" }),
        },
        new DeletePrintJobsRequest([Id, OtherId]),
        new PrintJobsDeleted(12, 1),
        new PrintTotals(1, 0, 0, 0, TimeSpan.FromHours(1), 0, 1500, 1, 1),
        new PrinterPrintStatistics(Id, "Voron", new PrintTotals(1, 0, 0, 0, TimeSpan.FromHours(1), 0, 1500, 1, 1)),
        new MaterialPrintStatistics("PETG", new PrintTotals(1, 0, 0, 0, TimeSpan.FromHours(1), 0, 1500, 1, 1) { MeasuredFilamentGrams = 4.5 }),
        new GetPrintStatisticsQuery { PrinterIds = [Id], MaterialTypes = ["PETG"], From = At, To = At.AddDays(30) },
        new PrintStatisticsResponse(
            new PrintTotals(8, 1, 2, 1, TimeSpan.FromHours(30), 1, 52000, 9, 8d / 9)
            {
                MeasuredFilamentGrams = 150.5,
                EstimatedFilamentGrams = 32.25,
                JobsWithoutFilamentGrams = 3,
            },
            [new PrinterPrintStatistics(null, "Old printer", new PrintTotals(0, 0, 0, 1, TimeSpan.Zero, 1, 0, 0, null))])
        {
            Materials =
            [
                new MaterialPrintStatistics("PLA", new PrintTotals(8, 1, 2, 0, TimeSpan.FromHours(29), 0, 52000, 9, 8d / 9)),
                new MaterialPrintStatistics(null, new PrintTotals(0, 0, 0, 1, TimeSpan.Zero, 1, 0, 0, null)),
            ],
        },
        new PrinterResponse(
            Id, "X1C", "bambulab", new Dictionary<string, string> { ["host"] = "10.0.0.5" }, ["accessCode"], Enabled: true, 5,
            AgentId: OtherId, State: UniversalPrinterState.Paused),
        new UserResponse(Id, "Local user", "local@example.com"),
        new UserPrinterAction(Id, "Purge line", "G1 X{x} F3000", PrinterActionDanger.High, [UniversalPrinterState.Idle, UniversalPrinterState.Paused])
        {
            Color = "D64545",
            Parameters =
            [
                new SettingField("x", "X", SettingFieldType.Text, DefaultValue: "10"),
                new SettingField("material", "Material", SettingFieldType.Choice, DefaultValue: "PLA", Choices: ["PLA"]),
            ],
            ChoiceValues = [new UserPrinterActionChoice("material", "PLA", new Dictionary<string, double> { ["temp"] = 210.5 })],
        },
        new UserPrinterActionChoice("material", "PETG", new Dictionary<string, double> { ["nozzle"] = 240, ["bed"] = 80 }),
        new PrinterActionPins { PrinterVersion = 7, Pinned = ["macro:PURGE"], Unpinned = ["light"] },
        new PrinterActionPreferences(new PrinterActionPins { PrinterVersion = 7, Pinned = ["light"] }, ["macro:PURGE"], [new PrinterActionOverride("light") { Color = "4C9AFF" }]),
        new OfferedPrinterActions(
            [new PrinterActionDescriptor("light", "Light", PrinterActionKind.Toggle, PrinterActionDanger.Low, [UniversalPrinterState.Idle]) { IsOn = true }],
            new PrinterActionPreferences(new PrinterActionPins { PrinterVersion = 7 }, [], [])),
        new MissingPrinterAction("macro:OLD") { Name = "Old", IsCustomized = true, IsHidden = true, IsPinned = true, IsUnpinned = true, IsOrdered = true },
        new MissingPrinterActions(7, [new MissingPrinterAction("macro:OLD") { IsHidden = true }]),
        new PrinterActionOverride("macro:HOME_LAZY")
        {
            Name = "Home", Description = "Homes the axes that are not homed", Icon = "home", Color = "4C9AFF",
            Danger = PrinterActionDanger.Low, AvailableStates = [UniversalPrinterState.Idle],
        },
        new PrinterActionSettings { Order = ["macro:HOME_LAZY", "light"] },
        new CreateWorkspaceRequest("Lab"),
        new UpdateWorkspaceRequest("Lab 2"),
        new WorkspaceResponse(Id, "Lab", 3, [Permission.View, Permission.ControlPrint]),
        new WorkspaceSummaryResponse(Id, "Lab", "Owner", 2, 1, 4, [Permission.ManageWorkspace]),
    ];
}
