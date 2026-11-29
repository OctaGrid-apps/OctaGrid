# Architecture review

Date: 2026-11-16. Reviewed at commit `92cf882` (version `1.0.24-pre-alpha`). Replaces the review of 2026-11-11 at `0c47832`.

**Scope.** Project structure, project and package references, contract and SDK surfaces, data model shape, composition roots, and how they fit [ROADMAP.md](ROADMAP.md). Findings come from reading the code; nothing was run. Method bodies were read only where a finding depends on them (the Local adapters, service authorization, agent resolution).

**Levels.**

| Level | Meaning |
|---|---|
| Critical | Blocks a roadmap item or forces a breaking rewrite later. Fix now, while pre-alpha makes it cheap. |
| Major | Will cause significant rework or friction when the roadmap item starts. Plan it before that item. |
| Minor | Local inconsistency or hygiene problem. Fix opportunistically. |
| Suggestion | Optional improvement or alternative design. |
| Information | Observation, no action needed. |

Finding ids are kept from the previous review so they can be traced. New findings start at M9.

## Summary

Three of the four Critical findings are closed. The agent is now reached only through `IAgentLink` with a transport-agnostic message set, printer secrets are encrypted and write-only, and application services are scoped. The project split (`Data`, `Data.Sqlite`, `Agent.Hosting`, `Extensions.Models`) matches the planned deployment units.

What still stands between the code and the roadmap:

1. **C4.** There is still no durable event stream and no print-job concept. Metrics, challenges and notifications all wait on it.
2. **M9 and M11 (fixed since).** The backend half of the agent link lived in `Client.Local`. It is now in `Application`, push trigger included, and the link performs the handshake, reports agent availability and splits events from telemetry.
3. **M4.** Roles are stored but never checked, and the account that owns billing limits has no entity. The plan for roles is in [PERMISSIONS-PLAN.md](PERMISSIONS-PLAN.md).

## Status of the previous findings

| Id | Finding | Status |
|---|---|---|
| C1 | No agent seam | **Fixed** (#50, #51, #60, #61). `IAgentLink`, `Protocol/AgentLink` messages with envelopes and correlation ids, `AgentRequestDispatcher`, uploads instead of paths, extensions per agent. Leftovers are in M11. |
| C2 | Printer secrets in plain text | **Fixed for Local mode** (#40). `Printer.ProtectedSecrets` is AES-GCM encrypted, the key comes from `ISecretKeySource`, `PrinterResponse` returns only `SecretKeys`. The Remote-mode question is M12. |
| C3 | Singleton services over one `DbContext` | **Fixed** (#39). Scoped services, one scope per call, `ValidateScopes`, guarded by `LocalModeCompositionTests`. |
| C4 | No durable, unified event stream | **Open**, unchanged. |
| M1 | `Client.Contracts` shaped for in-process calls | **Partly fixed.** Extensions calls name the agent and take streams. The rest is open. |
| M2 | Project boundaries | **Mostly fixed** (#48, #49). Open: no agent executable, no server or remote client, Windows-only desktop head. |
| M3 | Composition root split | **Open.** Only scope validation was added. |
| M4 | Tenancy and agent model | **Partly fixed** (#60). A printer has one agent and Local mode provisions a real `Agent` row. Account, permissions and the multi-workspace case are open. |
| M5 | `Protocol` serves three audiences | **Fixed** (#49). SDK model types are in `Extensions.Models`; the SDK does not reference `Protocol`, and `SdkDependencyTests` enforces it. |
| M6 | SDK types hard to extend | **Open**, unchanged. |
| M7 | Roadmap features without client or data contract | **Open**, unchanged. |
| M8 | No serialization contract | **Partly fixed** (#50). Agent messages have wire-name and round-trip tests. Open: source-generated JSON, API baseline, client DTO coverage. |

## Critical

### C4. No durable, unified event stream

- Printer events are kept in memory per printer in `Agent.Core` (`PrinterEventLog`, 200 entries by default) and are lost on restart. The backend never stores them; it only relays `PrinterEventRecorded` to the client.
- The application layer publishes only `EntityChanged` through `IMessagePublisher`.
- `IClientMessageHandler` has one `Handle` overload per message type, so every new event type changes the contract. `LocalAgentNotifications` mirrors that with a `switch`.
- `AgentNotificationEnvelope` carries only `AgentId` and the notification: no event id, sequence, occurred-at or schema version. `PrinterEventRecorded` has no workspace id.
- There is no print-job entity, so "prints finished" has nothing to count.
- `PrinterStatus.State` is written once when a printer is created and never updated, yet `PrinterResponse.ConnectionState` returns it. Printer state lives only in telemetry.

**Impact.** The roadmap puts metrics, challenges, notification subscriptions and in-app notifications on "the same event stream". That stream does not exist, and the current pieces cannot be joined without changing `Protocol`.

**Recommendation.**
- Add an event envelope to `Protocol`: `EventId`, `Type` (stable string), `WorkspaceId`, `PrinterId?`, `AgentId?`, `OccurredAt`, `Payload`, schema version.
- Have the backend consume agent notifications in `Application` (it subscribes to `IAgentLink`), persist events, and fan out to subscribers: client push, metrics projector, notification dispatcher.
- Add a `PrintJob` entity (start, end, result, file, printer) produced from state transitions. Metrics read from it.
- Replace the per-type `Handle` overloads with one envelope handler or a subscription API.
- Either update `PrinterStatus` from the same consumer or remove it and `ConnectionState` from the response.

## Major

### M9. Backend logic for the agent link lives in `Client.Local` (new)

> **Status: fixed after this review.** `PrinterCommandsService`, `ExtensionsService` and `AgentProfilesService` in `Application` now own routing, authorization and what an agent is sent; the Local adapters only forward to them as the local user, and `Application.Tests` covers them with a recording link. The trigger moved too (with M11): `AgentProfilesPublisher` is an outbox handler that pushes to every agent a saved printer change affects, the previous one included, and skips agents that are not connected. A host only pushes when an agent connects; `LocalAgentSynchronizer` is gone.

`IAgentLink` is defined in `Application`, but everything that used it was in the Local adapter project:

- `LocalAgentCommands` resolved the printer's agent, authorized the user, merged saved secrets into a connection test and sequenced upload-then-store.
- `LocalExtensionsClient` forwarded any `agentId` the UI passed with no check that the user may manage that agent. It was safe only because `InProcessAgentLink` rejects every id except the local agent's.
- `LocalAgentSynchronizer` and `LocalPrinterProfiles` decided when an agent gets its printers and built the profiles.

**Impact.** `AGENTS.md` says services authorize inside the service because the same service will back a server. For agent operations there was no such service, so `OctaGrid.Server` would have re-implemented routing, authorization and profile sync, and the extensions path would have shipped without authorization.

### M10. Withdrawn

This finding said Local mode cannot run printers outside the local agent's workspace. It was wrong as a defect: Local mode is one implicit user, one workspace and one agent by design, and `MainView` already hides the workspace and agent pages unless the mode is Remote. Nothing to fix. The backend would still accept a second workspace or agent if a caller asked for one; that is not reachable from the Local UI.

### M4. Tenancy and permissions are undecided in the data model

- `PairingCode.AccountId` refers to an account that has no entity. Billing is per account by printers, agents and workspaces, so the owner of those limits must exist. `PairingCode` is not used by any service yet.
- `Role` (Owner, Admin, Reader) was assigned but never checked: `ValidateUserAccess` tested membership only, so a `Reader` could delete printers and send console commands. **Fixed after this review:** every service call now requires a `Permission` through `WorkspaceAccess`, and `RolePermissions` is the one table of what each role may do (see [PERMISSIONS-PLAN.md](PERMISSIONS-PLAN.md)).
- There is no permission concept in `Protocol`, so the UI cannot ask what the current user may do (console, custom commands, Expert mode).

**Recommendation.** Decide account versus workspace-owner. Replace `ValidateUserAccess` with a check that takes the required permission, and expose the current user's permissions per workspace in `Protocol`.

### M11. Agent link leftovers (from C1)

> **Status: fixed after this review.** Every link now runs `AgentHandshake` before it lets requests through. Local mode runs it too, on first use. `IAgentLink.GetConnectionState` reports `Online`, `Offline` or which side needs an update, a request to an agent that cannot be reached fails with `AgentUnavailableException`, and `AgentResponse.Connection` shows the state on the Agents page. Connectors are read per agent (`IAgentCommandsService.GetConnectorsAsync`, `PrinterCommandsService.GetConnectors`) into the client's `ConnectorCatalog`, and a new printer is tested by the agent it would be created with (`TestConnectionAsync` takes the workspace and an optional agent). Notifications arrive as `AgentNotificationSubscription`s, one per `AgentNotificationChannel`. Events are unbounded and keep their order; telemetry keeps only the latest snapshot of each printer. The stubs and `LocalConnectorCache` are removed. Still open: the new-printer dialog takes the user's only agent, so Remote mode needs an agent picker there. The JSON loopback link (M2) is not written yet.

- **Handshake is defined but never performed.** `AgentHello`, `AgentHelloResult` and `AgentProtocol.Version` exist and round-trip in tests, but `IAgentLink` has no handshake and Local mode never exchanges one. The "update required" state is therefore untested.
- **No agent availability.** `IAgentLink` cannot say whether an agent is connected, and there is no `AppException` for "agent offline". Remote mode needs both, and the UI needs to show them.
- **Connectors are still agent-less in the client contract.** `IAgentCommandsService.Connectors` is a synchronous property fed by `LocalConnectorCache`, and `TestConnectionAsync` for a new printer names no agent, although `CreatePrinterRequest` has `AgentId`. Each remote agent has its own connector set and versions.
- **Notifications are a synchronous callback.** `Subscribe(Action<AgentNotificationEnvelope>)` runs on agent threads with no backpressure, and telemetry shares the channel with events and console lines. Telemetry is meant to go over WebRTC, the rest over SignalR.
- **Dead stubs.** `IMessageHandler` and the empty `MessageHandler` are still registered by `AddOctaGridAgent`; `ICommandService` is implemented only by `LocalAgentCommands` and consumed by nothing.

### M12. Where Remote mode keeps printer secrets (from C2)

`PrinterProfiles.ForAgent` decrypts secrets and merges them into `PrinterProfile.Settings`, which `ApplyPrinterProfilesRequest` carries to the agent. In Remote mode the server would hold the key and see every access code in clear. `Agent.PublicKey` exists but is unused.

**Recommendation.** Decide before the server exists: encrypt secrets to the agent's key so the server stores ciphertext it cannot read, or accept server-readable secrets and document it. The first changes `CreatePrinterRequest` handling and the profile message, so it is cheaper now.

### M1. `Client.Contracts` is still shaped for in-process calls

- `OctaGridDataPaths` (file system, `Environment.SpecialFolder`, creates directories) lives in `Client.Contracts` and is used by `Client`, `Client.Local` and `Client.Desktop`. A WASM client inherits it. Move it to the hosts, behind options each host fills.
- `ICurrentUserAccessor` exposes `SetCurrentUserId`. That is Local-mode plumbing. Remote mode needs a session (OIDC sign-in through the provider, tokens, expiry, sign-out). The password-based `IAuthClient` was removed in #75. Define one session contract both modes implement.
- `IClientRuntime` has only `StartAsync`: no connection state, no handshake result, no "update required" state.
- Telemetry for every printer is pushed to one handler. Remote mode should be subscription based (only printers on screen). Add subscribe/unsubscribe now and let Local mode implement it trivially.
- No paging on list calls except the console and event pages.
- Naming and shape noise that becomes wire-contract noise: `Async` suffix on two interfaces only, `List<T>` and `IEnumerable<T>` returns, `deviceId` versus `printerId`, `PrinterResponse.ConnectionState` and `AgentResponse.Status` as strings, `AgentResponse.Token` holding the token prefix.

### M2. Missing deployment units

| Today | Problem | Target |
|---|---|---|
| No agent executable | `AddOctaGridAgent` has one caller, the client. | `OctaGrid.Agent` (Generic Host, Windows/Linux/Docker) using `Agent.Hosting`. |
| No server, no remote client | `Client.Contracts` and `IAgentLink` each have one implementation. | `OctaGrid.Server`, `OctaGrid.Data.Postgres`, `OctaGrid.Client.Remote`. |
| `Client.Desktop` targets `net11.0-windows10.0.19041.0` | Linux and macOS cannot reuse the head. | Cross-platform `Client.Desktop` plus `Client.Windows` for Mica, Store, MSIX and credential services. `Client.Browser` for WASM. |

A second implementation is the only proof a seam works. A JSON loopback `IAgentLink` (serialize every envelope, then dispatch) used in tests would exercise the wire format in Local mode at almost no cost, before any server exists.

### M3. Composition root is split across a static and two projects

- `Program.cs` creates the `ServiceCollection`, `App.RegisterAppServices` (in the UI library) builds the provider and stores it in the static `App.Services`, and `AddLocalMode` then runs migrations synchronously before the UI starts.
- Mode selection is commented out, and `App` forces `ClientMode.Local` on every start.
- `IClientRuntime` re-implements `IHostedService`. There is no Generic Host, options or configuration pipeline, although the agent and server will use all three. `Microsoft.Extensions.Configuration` is referenced by `Client.Desktop` but the settings are a hand-written JSON store.
- `ValidateScopes` is on; `ValidateOnBuild` is not.

**Recommendation.** `Client` exposes `AddOctaGridClientUi()` and never builds a provider. Each head builds the container. Model the chosen backend as a session scope so switching Local/Remote does not need a restart. Run migrations asynchronously behind a loading state.

### M6. SDK types are hard to extend additively

- `PrinterTelemetry` is a mutable record with fixed nozzle and bed fields. Multiple extruders, chamber, fans and material systems have no place. Prefer an immutable snapshot with a list of typed readings.
- SDK contracts are interfaces. Adding a member to `IConnectorContext` or `IPrinterSession` breaks every extension. Prefer abstract base classes or context objects for anything the host passes in.
- `IConnectorContext` offers only a logger and a data directory. Connectors will need `TimeProvider` and HTTP client creation.
- `PrinterProfile.Settings` mixes plain settings and secrets, so a connector cannot tell which values must not be logged.
- `ExtensionManifest` in `Extensions.Abstractions` carries parsing and validation (JSON, regex). That is host logic. The only `kind` is `connector`, while notification channels are a likely second kind.
- Capabilities are declared twice (flags enum and implemented interfaces) and reconciled by `CapabilityInspector`. Derive one from the other.

This is the last cheap moment for these: the SDK surface is additive-only once publishing resumes.

### M7. Roadmap features have SDK support but no message, client or data contract

- **Custom commands:** `ICustomCommands` and descriptors exist. There is no agent request for executing one, no client method, and no entity for user-defined commands, their permission or an audit trail.
- **Discovery:** `IPrinterDiscovery` exists. There is no agent request and no streaming client contract.
- **Notifications:** `INotificationService` is a UI toast service. Subscriptions and channels have no model (see C4).

### M8. Serialization contract is only half there

Agent messages are covered by `AgentMessageSetTests` (wire names fixed, every message round-trips in its envelope, unknown names rejected). Still missing:

- `JsonSerializerContext` for `Protocol`. WASM (trimming, AOT) needs source-generated JSON, and polymorphic `$type` handling should be proven under it.
- Tests for the client/server DTOs (`PrinterResponse`, requests, `EntityChanged`).
- A public API baseline (`Microsoft.CodeAnalysis.PublicApiAnalyzers`) for `Protocol`, `Extensions.Models` and `Extensions.Abstractions` to enforce the additive-only rule.

## Minor

- **Stale package versions.** `Directory.Packages.props` has 16 versions with no `PackageReference` in any project: `Avalonia.Controls.ColorPicker`, `AvaloniaUI.DiagnosticsSupport.HotReload`, `SharpCompress`, `Microsoft.Extensions.Logging.Abstractions`, `Microsoft.Extensions.Configuration.Abstractions`, `Microsoft.Extensions.DependencyInjection.Abstractions`, `Microsoft.Extensions.Hosting`, `Aspire.Npgsql.EntityFrameworkCore.PostgreSQL`, `Microsoft.VisualStudio.Azure.Containers.Tools.Targets`, `Microsoft.Extensions.Http.Resilience`, `Microsoft.Extensions.ServiceDiscovery` and five `OpenTelemetry.*` packages.
- **Unused references.** `Avalonia.Controls.WebView` is referenced by the platform-neutral `Client` project and used nowhere. `Client.Desktop` has an empty `AddWebRtc` and a commented-out `AddRemoteMode` branch.
- **Stale comment.** `OctaGrid.Client.csproj` says the UI depends on `IAgentHost`, on `OctaGrid.Application` and on `ITelemetryStream`. None of that is true, and the second must never be.
- **Dead code in `Application`.** Fixed in #75: `AuthService` and `UsersService.GetOrCreate` are removed, and Local mode finds its user through `UserProvisioning` by a fixed login.
- **Unused data model.** `Agent.TokenHash`, `Agent.PublicKey`, `Agent.LastSeenAt`, `AgentStatus.LastConnectedAt` and `PairingCode` are written by nothing. Keep them only if the pairing design is settled; the pre-alpha policy makes re-adding them free.
- **Email in logs.** Fixed in #75: sign-in and registration left the backend, and `UserProvisioning` logs only the user id and issuer.
- **Connector data root is not configurable.** `ConnectorContext.DefaultRoot` hard-codes `LocalApplicationData/OctaGrid/connectors`, and `AgentHostingOptions` has no setting for it, while the rest of the agent's paths come from the host. It matters for the Docker agent and for tests. `ConnectorContext` also uses a primary constructor, against the convention.
- **Time.** `OctaGridContext`, `PairingCode` and `WorkspacesService` call `DateTimeOffset.UtcNow` instead of taking a `TimeProvider`.
- **`Entity` conventions.** `PairingCode`, `PrinterStatus` and `AgentStatus` do not derive from `Entity`.
- **Dependency rules are only partly tested.** `SdkDependencyTests` covers the SDK. Nothing checks that `Client` and `Client.Contracts` stay free of `Application`, `Data` and `Agent.Core`, or that only `Agent.Hosting` references connectors.
- **Documentation rule not enforced.** `Protocol` and `Extensions.Models` suppress `CS1591` although every public member must be documented.
- **No warnings-as-errors.** The build must be warning-free, but `TreatWarningsAsErrors` is not set; only the stop hook checks.
- **Test gaps.** No test project for `Client.Local` (its one test sits in the Windows-only `Client.Desktop.Tests`), `Data` or `Agent.Hosting`. `Application.Tests` covers printers, dashboards and the secret protector, not agents, workspaces or users.
- **Typo in public API.** `AddOctoGridClientLocal` (Octo, not Octa).
- **`Protocol` is still packable** although extensions no longer need it.
- **Docs.** `EXTENSIONS.md` has a duplicated "Not available yet" heading. This file and `ROADMAP.md` are not committed and nothing links to them.

## Suggestions

- **Aspire.** The stale package list suggests an Aspire AppHost was planned. When the server starts, add `OctaGrid.AppHost` and `OctaGrid.ServiceDefaults` rather than wiring OpenTelemetry and health checks per project.
- **Billing boundary.** Define `ILimitsPolicy` (printers, agents, workspaces) in `Application` now with an unlimited default. The hosted build replaces it; the open-source core never references billing.
- **Out-of-process extensions.** The manifest already has `alias`. If Store extensions go out of process, the agent message set can double as the extension host protocol.
- **Trimming.** Mark `Extensions.Models`, `Protocol` and `Client.Contracts` `IsTrimmable` and `IsAotCompatible` to catch WASM problems at build time.
- **Client models.** `Client/Models` duplicates `Protocol` DTOs (`Printer`, `Agent`, `Workspace`). Keep only where the UI adds state.
- **CI on Linux.** Everything except `Client.Desktop` targets `net11.0`. Building and testing those projects on Linux in CI would protect the agent and server targets before they exist.
- **Architecture decision records.** The decisions in M4 and M12 are worth one short ADR each in `docs/`.

## Information

- `Client` to `Client.Contracts` to `Protocol` is clean and enforced by references. Built-in connectors reference only the SDK, like third-party ones, and only `Agent.Hosting` references them.
- `Agent.Core` has no EF and no UI dependency. `Application` has no transport dependency. The agent never reads the database; its printers are pushed.
- The agent message set is closed and versioned: every request names its reply type, wire names are pinned by tests, errors cross the link as `AgentError` and come back as the matching `AppException`.
- File content crosses the link as a chunked upload with size limits and abandonment cleanup, so the same path works over SignalR.
- Printer secrets are bound to the printer id as the encryption purpose, so a copied ciphertext does not decrypt for another printer.
- Central package management, a single `Directory.Build.props`, and one version line are in place. All `Microsoft.Extensions.*` and EF Core packages in use are on 11.0.0.
- `AppException` with `TypeUri` and `Title`, `Entity.Version`, and `EntityChanged` carrying version and workspace id are good foundations for REST, ETags and client cache invalidation.
- Extensions load in separate `AssemblyLoadContext`s with shared SDK assemblies, with trust and host-range checks.
- `prototypes/store-extensions` exists on disk but is not tracked in git.

## Suggested order

1. **M9** (move agent-link logic into `Application`). Done.
2. **M4** (permissions first, see [PERMISSIONS-PLAN.md](PERMISSIONS-PLAN.md); then the account entity), then regenerate `InitialCreate` if entities change.
3. **M11** (handshake and agent availability in `IAgentLink`, agent-aware connector calls, remove the stubs). Done; the JSON loopback link from M2 is still to come as its end-to-end test.
4. **C4** (event envelope, backend event consumer, `PrintJob`). Metrics, challenges and notifications build on it.
5. **M6** (SDK shape) and **M12** (secret custody) before SDK publishing or the server, whichever comes first.
6. **M1 and M3** (session contract, data paths, hosting), then `OctaGrid.Agent`, `Client.Remote` and `OctaGrid.Server`.
