# Agent communication and contracts

## Routing and delivery

- The backend reaches an agent **only** through `IAgentLink`, with `Protocol/AgentLink` messages. What is sent, to which agent and for which user is decided in `Application` services; `Client.Local` adapters only forward to them as the local user (`LocalCalls`) and never call `IAgentLink` for a user's request themselves. Nothing outside `Agent.Core`/`Agent.Hosting` calls `AgentWorker` (Local mode holds it only to stop it on exit). The agent gets its printers pushed (`ApplyPrinterProfilesRequest`); it never reads the database. A printer has one agent (`Printer.AgentId`, null until assigned) and its commands go to that agent; find it for a user only through `PrinterRouting`, which also checks the permission, and never send a printer command to an agent picked any other way. Local mode's in-process agent is an ordinary `Agent` row, provisioned at startup (`LocalAgent`). Check every value a user sends to a printer or its files after the permission and before the request is sent. Check it again in `AgentRequestDispatcher` or `Agent.Core`, because an agent does not trust its backend blindly. A rule both sides need lives in `Protocol` or `Extensions.Models` (`PrinterFileNameRules`, `PrintStartChoicesRules`, `ConsoleCommandRules`). File content crosses the link as an upload (`AgentLinkUploads.UploadAsync`), never as a path or a stream. The agent keeps uploads, downloads and copies of developer extensions in folders made with `PrivateFolder`, by default under `AgentLocalData.Temporary`, never directly in the system's temporary folder, which other accounts share on Unix. A link lets requests through only after `AgentHandshake` accepted the agent, and an agent it cannot reach fails as `AgentUnavailableException`, never `NotFoundException`. Agents get their printers again after a saved change through the outbox: `AgentProfilesPublisher` only requests the push, and `AgentProfilePushes` sends it apart from the outbox, each agent on its own, with requests for a busy agent merged. It skips a set equal to the one the agent confirmed last (`AgentProfilesService.PushIfChanged`). A host pushes only when an agent connects, and then always sends the set (`Push`), because the agent may have lost it. Pushes to one agent run one at a time (`AgentPushGate`), so an older set never arrives last. A push that fails goes to `AgentProfileRetries` (like `LibraryContentRetries`, a `BackgroundRetries`). Every host runs `AgentProfilePushes` and `AgentProfileRetries` next to `OutboxDispatcher`. What an agent reports while it is not connected is lost. A transport calls `AgentRequestDispatcher.Connect` once for each accepted handshake and disposes the result when the connection is lost: it sends every printer's last state changes (with `Previous` null, so `PrintJob.Follow` treats them as seen after a gap) before any newer change, and then the action lists of the online printers. The backend ignores a state change without `Previous` when it knows of something later about the printer's prints, because another agent may have run the printer meanwhile. It compares the times agents report, so a clock that was set back can make it ignore a change it needed. The backend must finish or drop what an old connection sent before it reads the new one. Only the change that tells how the last print stands is kept, so when more than one print ran meanwhile the earlier ones are not sent: they can be missing, or the job that was running can get the end of a later print of the same file or no known outcome. Read notifications from an `IAgentLink.Subscribe` channel: events keep every message, telemetry keeps only the latest snapshot of each printer.
- Extensions belong to an agent: every `IExtensionsClient` call names the agent, and the UI picks it from `AgentDirectory`. Resolve a printer's connector capabilities using its assigned agent and connector id (`ConnectorCatalog.Find(agentId, connectorId)`); the merged `ConnectorCatalog.Connectors` is only for lists that do not depend on an agent. Contracts carry file content as a `Stream` the client opened, never a client file path (WASM has none); only the developer folder is a path, on the agent's machine.

## Wire contracts

- Agent messages (`Protocol/AgentLink`): every request derives from `AgentRequest<TReply>`, and every request, reply and notification is listed on its base type with a `JsonDerivedType` wire name. Wire names never change or get reused. A new message needs its wire name, a sample in `AgentMessageSamples` and its name in the expected list in `AgentMessageSetTests`. Messages that carry secrets (`ApplyPrinterProfilesRequest`, `TestConnectionRequest`) are never logged.
- JSON: every transport writes `Protocol` types with `ProtocolJson.Options` (source-generated, web defaults), never reflection-based options, so they keep working trimmed and on WASM. A type a transport sends on its own gets a `[JsonSerializable]` in `ProtocolJsonContext`; a new client/server DTO gets a sample in `ClientDtoSamples`. `Protocol.Tests` runs with reflection serialization off, which is what proves it.
- Enums travel by name. Every enum of the contract has `WireEnumConverter<T>` and a row in `WireEnumTests`. An unknown name is read as the value marked `[WireFallback]`, so mark one that is safe to act on (a danger as `High`, a printer state as `Offline`) or add an `Unknown` value; an enum without a mark refuses it. A flags enum drops unknown flags. A list that allows something (permissions, the states an action may run in) uses `WireEnumListConverter<T>`, which leaves unknown values out: a fallback there would allow what nobody chose. A changed action left with no states then runs in none. A value that grants something is refused when unknown, whatever the fallback of its enum (`GrantedDangerConverter`). Elsewhere numbers are still read, because earlier versions wrote them to files.
- Unknown messages: an envelope whose request or notification has an unknown wire name is still read, with `UnknownAgentRequest` or `UnknownAgentNotification` in it. The agent answers the request with an error under its correlation id, and `AgentNotificationFanOut` skips the notification. Replies have no such stand-in, so a request never changes its reply type. A known message with invalid content still fails.
- Version compatibility: client, agent and extensions update independently. Connect with a version handshake and show an "update required" state instead of failing; disable incompatible extensions rather than crashing.

## Trusting a printer's identity

A condition with `IdentityToTrust` waits for the user. `printers.trust-identity` carries back exactly the value that was
shown, and the connector refuses any other, so a change while the user decides is never approved. It needs
`ManagePrinters`: whoever may approve decides which device gets the printer's saved secrets, also without
`ExportPrinterSecrets`. The agent stores the decision; the backend does not.

## Action confirmation

Before counting another day toward expiry of missing actions, the host asks the assigned agent for the current
list. Only a complete online inventory sets `PrinterActionsReply.IsComplete`. An absent flag, incomplete discovery
or failed request preserves saved settings and pauses the count. A restored action stops counting immediately.
The same read precedes clearing them at a user's request, which fails without a change when the list is not complete.
The agent is first sent its printers if they changed, so that it does not list the actions of a connector the printer no
longer uses.

Capture the displayed `ConfirmationRevision` before opening a dialog. Keep it in `PrinterActionRun.ConfirmedRevision`
with the chosen arguments and toggle state until execution. Never reconstruct a missing revision from a fresh list.
The nullable fields allow older messages to decode. The application sends only `actions.run-confirmed`, so a
version 1 peer that knows only `actions.run` cannot ignore the precondition. Never downgrade or retry.
Both request handlers enforce the check. A missing or unsupported fingerprint requires a refresh or an update.
On `ActionChangedException`, refresh and require a new decision. On uncertain delivery, check the printer first.

The agent hashes a v1 JSON array with SHA-256, encoded as `v1:` and 64 uppercase hexadecimal digits.
It binds the printer, connector and target to the effective definition, including code, choice mappings,
parameters, danger and states. Credentials, cosmetics, list order, live state and toggle readings are excluded.
Keep the format stable or introduce another prefix. A match identifies the definition only. Check permissions,
input limits and live state independently at dispatch. See [connector requirements](EXTENSIONS.md#printer-actions).

## Future server and REST API (when `OctaGrid.Server` is added)

Not present today; design new contracts so this is a thin layer, not a rewrite.
- ASP.NET Core with Minimal APIs (or controllers) over `Application` services; OpenAPI generated; endpoints return `Protocol` DTOs, never entities. `Program.cs` stays small: extension methods per feature.
- REST: plural-noun resources (`/api/v1/workspaces/{id}/dashboards`), correct verbs and status codes (`201` + `Location`, `204`, `404`, `409`, `422`), `application/problem+json` errors, URL-segment API versioning, cursor/offset pagination with `GetXxxQuery` objects, optimistic concurrency via `ETag`/`If-Match` backed by `Entity.Version`, idempotency for retried commands.
- AuthN/Z: tenant (workspace) scoping enforced server-side on every request; device-code style one-time **pairing code** for headless agents; HTTPS only; rate limits; per-account limits (printers/agents/workspaces) must be enforceable but disabled in self-hosted builds, and billing code stays separable from the open-source core.
- Real-time: strongly typed SignalR hubs carry messages and telemetry between client, server and agent. Telemetry stays on its own notification channel, where only the latest snapshot of each printer matters. Keep message types transport-agnostic in `Protocol`.
- Camera video (planned): WebRTC, direct between agent and client where the network allows it and through a TURN relay otherwise, with SignalR for its signalling. Never send video over SignalR.
- Observability: structured logs, OpenTelemetry, health checks (`/health/live`, `/health/ready`).
