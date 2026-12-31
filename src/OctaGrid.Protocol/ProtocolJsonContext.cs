using System.Text.Json;
using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Extensions;
using OctaGrid.Protocol.Library;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Places;
using OctaGrid.Protocol.Printers;
using OctaGrid.Protocol.PrintHistory;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Protocol;

// The roots: what a transport sends on its own. Types they contain, and the derived types listed on the
// polymorphic message bases, are generated with them.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(AgentHello))]
[JsonSerializable(typeof(AgentHelloResult))]
[JsonSerializable(typeof(AgentRequestEnvelope))]
[JsonSerializable(typeof(AgentReplyEnvelope))]
[JsonSerializable(typeof(AgentNotificationEnvelope))]
[JsonSerializable(typeof(CreateAgentRequest))]
[JsonSerializable(typeof(UpdateAgentRequest))]
[JsonSerializable(typeof(AgentResponse))]
[JsonSerializable(typeof(IReadOnlyList<AgentResponse>))]
[JsonSerializable(typeof(IReadOnlyList<AgentConnectorsResponse>))]
[JsonSerializable(typeof(CreatePlaceRequest))]
[JsonSerializable(typeof(UpdatePlaceRequest))]
[JsonSerializable(typeof(PlacePrinterRequest))]
[JsonSerializable(typeof(PlaceResponse))]
[JsonSerializable(typeof(IReadOnlyList<PlaceResponse>))]
[JsonSerializable(typeof(ExtensionInfo))]
[JsonSerializable(typeof(IReadOnlyList<ExtensionInfo>))]
[JsonSerializable(typeof(ExtensionInstallResult))]
[JsonSerializable(typeof(LibraryResponse))]
[JsonSerializable(typeof(LibraryFileResponse))]
[JsonSerializable(typeof(LibraryFolderResponse))]
[JsonSerializable(typeof(EntityChanged))]
[JsonSerializable(typeof(AgentConnectorsChanged))]
[JsonSerializable(typeof(ConsolePage))]
[JsonSerializable(typeof(PrinterEventPage))]
[JsonSerializable(typeof(PrinterBackfill))]
[JsonSerializable(typeof(IReadOnlyList<PrinterBackfill>))]
[JsonSerializable(typeof(GetPrintHistoryQuery))]
[JsonSerializable(typeof(PrintHistoryPage))]
[JsonSerializable(typeof(GetPrintStatisticsQuery))]
[JsonSerializable(typeof(PrintStatisticsResponse))]
[JsonSerializable(typeof(PrintRepeatPlan))]
[JsonSerializable(typeof(DeletePrintJobsRequest))]
[JsonSerializable(typeof(PrintJobsDeleted))]
[JsonSerializable(typeof(CreatePrinterRequest))]
[JsonSerializable(typeof(UpdatePrinterRequest))]
[JsonSerializable(typeof(UpdatePrinterIdentityRequest))]
[JsonSerializable(typeof(GetPrintersQuery))]
[JsonSerializable(typeof(PrinterResponse))]
[JsonSerializable(typeof(UserPrinterAction))]
[JsonSerializable(typeof(IReadOnlyList<UserPrinterAction>))]
[JsonSerializable(typeof(PrinterActionOverride))]
[JsonSerializable(typeof(PrinterActionSettings))]
[JsonSerializable(typeof(PrinterActionPins))]
[JsonSerializable(typeof(PrinterActionPreferences))]
[JsonSerializable(typeof(OfferedPrinterActions))]
[JsonSerializable(typeof(MissingPrinterAction))]
[JsonSerializable(typeof(MissingPrinterActions))]
[JsonSerializable(typeof(IReadOnlyList<PrinterResponse>))]
[JsonSerializable(typeof(PrinterProfilesFile))]
[JsonSerializable(typeof(ExportPrinterProfilesRequest))]
[JsonSerializable(typeof(ImportPrinterProfilesRequest))]
[JsonSerializable(typeof(UserResponse))]
[JsonSerializable(typeof(CreateWorkspaceRequest))]
[JsonSerializable(typeof(UpdateWorkspaceRequest))]
[JsonSerializable(typeof(WorkspaceResponse))]
[JsonSerializable(typeof(IReadOnlyList<WorkspaceResponse>))]
[JsonSerializable(typeof(WorkspaceSummaryResponse))]
[JsonSerializable(typeof(IReadOnlyList<WorkspaceSummaryResponse>))]
[JsonSerializable(typeof(ConnectionTestResult))]
[JsonSerializable(typeof(IReadOnlyList<ConnectorDescriptor>))]
[JsonSerializable(typeof(IReadOnlyList<PrintMetadata>))]
[JsonSerializable(typeof(PrintThumbnail))]
[JsonSerializable(typeof(PrinterCamera))]
[JsonSerializable(typeof(PrintStartPlan))]
internal sealed partial class ProtocolJsonContext : JsonSerializerContext;
