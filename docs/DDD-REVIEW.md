# Domain-driven design review

Date: 2026-11-21. Reviewed at commit `df95484` (version `1.0.25-pre-alpha`).

**Scope.** The architecture seen from a domain-driven design point of view: bounded contexts and how they relate, aggregate boundaries, where domain rules live, and the ubiquitous language. Findings come from reading the code; nothing was run. It complements [ARCHITECTURE-REVIEW.md](ARCHITECTURE-REVIEW.md), which covers project structure and the roadmap fit.

## Summary

The application is a layered design with transaction-script services (`Application/Services`) over an anemic EF model (`Data/Models`). Projects are split by deployment unit (client, backend, agent, SDK), not by bounded context. For a pre-alpha product that is mostly configuration CRUD around one live-device core, this is a reasonable choice, and a full DDD restructuring is not recommended.

Two points need attention:

1. The core domain, printing, has no model on the backend. It exists only as volatile telemetry and in-memory logs on the agent. There is no print job and no domain event.
2. Invariants are spread across services, each enforcing its own rules, and some of them have no single owner.

## Bounded contexts

None of these are declared; they follow from the code.

| Context | Where it lives | Subdomain |
|---|---|---|
| Identity and access: `User`, `Workspace`, `WorkspaceMember`, role to permission, `PairingCode` | `Data/Models`, `Application/Authorization`, `UsersService`, `AuthService`, `WorkspacesService` | Generic |
| Fleet configuration: `Printer`, connector settings, secrets, agent assignment | `PrintersService` | Supporting |
| Agent management: `Agent`, `AgentStatus`, enrollment, printer profiles | `AgentsService`, `AgentProfilesService` | Supporting |
| Printer operations: live state, commands, console, events, telemetry history | `Agent.Core` (in memory), `PrinterCommandsService`, `PrinterWatchService` | **Core** |
| Extensions and connectors: manifest, install, trust, enable | `Agent.Core/Extensions`, `Extensions.*`, `src/Connectors` | Supporting, strategically important |
| Dashboards | `DashboardsService` | Supporting |
| Planned: print jobs, metrics and challenges, notifications | none | Core and supporting |

### Context map

- **Connectors are an anti-corruption layer.** Each one translates a vendor protocol (Bambu MQTT/FTPS, Moonraker) into `UniversalPrinterState` and `PrinterTelemetry`.
- **`Extensions.Models` and `Extensions.Abstractions` are a published language and open host service** for third-party connectors. They are versioned as a compatibility surface.
- **`Protocol/AgentLink` is the published language between backend and agent** (customer/supplier), with stable wire names, envelopes and a handshake.
- **`Client.Contracts` is an open host service for the UI**, so `Client.Local` and a future `Client.Remote` are interchangeable.

The strategic design is the strongest part of the architecture: the context boundaries that matter most (client, backend, agent, connector) are already enforced by project references and tests.

## Strengths

- **Ubiquitous language in the core.** `UniversalPrinterState` distinguishes `Error` (the printer is faulted) from `Failed` (the job ended badly), and `Connecting` from `Offline`. The extension-versus-connector naming rule applies the same discipline.
- **Policy object for authorization.** Services ask for a `Permission`, never a `Role`; the mapping lives only in `RolePermissions`.
- **Shared domain rule.** `ConsoleCommandRules` is in the shared kernel, enforced by the agent (`DeviceOrchestrator.SendConsoleCommandAsync`) and used by the client for feedback.
- **Explicit invariant for routing.** A printer has one agent (`Printer.AgentId`) and its commands go only to that agent.
- **One rich entity.** `PairingCode` has private setters, a factory and behaviour (`IsUsable`, `RegisterFailedAttempt`, `MarkConsumed`). It is the pattern the other entities can follow.
- **Domain-shaped failures.** The `AppException` family carries `TypeUri` and `Title`, independent of transport.

## Findings

### D1. The core concept `PrintJob` is missing

> **Status: fixed.** Agents send `PrinterStateChanged` for every printer (not only watched ones). `PrintJobRecorder` in `Application` consumes it and `PrintJobsService` applies it to the `PrintJob` aggregate (`PrintJob.Follow`), checking that the reporting agent runs the printer. Still open: no client contract or UI for jobs, and metrics are not built on them yet.

The backend has no print job, no state transitions and no history. Printer state is only in agent telemetry and is lost on restart. Metrics ("prints finished"), challenges and notifications on the [roadmap](ROADMAP.md) all need facts such as print started, completed, failed or cancelled, which follow from `UniversalPrinterState` transitions. This is the domain side of C4 in the architecture review.

**Recommendation.** Have `Application` consume agent notifications, derive job transitions, persist a `PrintJob` aggregate and raise domain events from it. Metrics and notifications read from those events.

### D2. Anemic model; invariants live in services

> **Status: fixed for workspaces, dashboards, members and printers.** `Workspace.Create` gives a new workspace its owner and default dashboard; `AddDashboard`, `SetDefaultDashboard`, `RemoveDashboard` and `EnsureDashboard` keep the dashboard rules; `Printer.Create`, `Reconfigure` (drops secrets on a connector change), `AssignTo` (same workspace only), `SetEnabled` and `StoreSecrets` replace the setters; `PrinterSecrets` holds the replace/remove/keep rule. These entities have private setters. Still anemic: `User`, `Agent`, `AgentStatus`, `DashboardWidget`.

All entities except `PairingCode` have public setters and no behaviour. Examples of rules that belong to an entity:

- **Printer secrets.** "Secrets belong to the connector they were entered for, so changing the connector clears them" and the encryption bound to the printer id (which forces the service to assign `Id` before saving) are in `PrintersService`. A `PrinterSecrets` value object and a `Printer.ChangeConnector(...)` method would own the rule.
- **Workspace creation.** "A new workspace gets an Owner membership and a default dashboard" is in `WorkspacesService.Create`. It belongs in a `Workspace.Create(...)` factory.
- **Default dashboard.** "Exactly one default and at least one dashboard per workspace" is spread over several queries in `DashboardsService.Create`, `SetDefault` and `Delete`. It is a workspace-level invariant with no single owner.

**Recommendation.** Move these rules into the entities step by step, following `PairingCode`: factories, intention-revealing methods, private setters. Services keep authorization, request validation, orchestration and I/O. The entities can stay in `OctaGrid.Data`; a separate domain project is not needed.

### D3. Aggregate boundaries are not declared

> **Status: fixed.** Declared in `AGENTS.md`. The dashboard list belongs to the `Workspace` aggregate rather than a `Dashboard` root, because its rules span all of a workspace's dashboards. The navigations between aggregates are gone (`Workspace.Agents`/`Printers`, `Printer.Workspace`/`Agent`, `Agent.Workspace`/`Printers`, `DashboardWidget.Printer`, `WorkspaceMember.User`, `User.WorkspaceMembers`); the foreign keys stay. A change to the dashboard list or members through the loaded workspace rotates the workspace's version, so concurrent changes conflict instead of breaking the rules. The database schema is unchanged.

`Workspace` has navigation collections to members, agents, dashboards and printers, which reads like one large aggregate, while the services treat each of them as an independent root. `DashboardWidget.Printer`, `Printer.Agent` and `Agent.Printers` cross aggregates by navigation.

**Recommendation.** Declare the aggregates and change one root per transaction:

| Aggregate root | Contains |
|---|---|
| `Workspace` | `WorkspaceMember` |
| `Printer` | settings, secrets |
| `Agent` | `AgentStatus` |
| `Dashboard` | `DashboardWidget` |
| `PrintJob` (new) | transitions |

Cross-root references go by id. Navigation properties may stay for read projections.

### D4. Language drift

> **Status: fixed.** A printer's state is a `UniversalPrinterState` everywhere: the Data-only `ConnectionState` is gone, `PrinterStatus` keeps the last reported state (fed by `PrinterStateChanged`, through `Printer.ObserveState`), and `PrinterResponse.State` returns it. `PrinterResponse.ConnectionState` and `PrinterConnectionState` are removed: nothing read them, and the SDK packages are not published yet. The agent, the commands contract and the client say printer instead of device (`PrinterOrchestrator`). The vocabulary is in [GLOSSARY.md](GLOSSARY.md). "Device" stays where a vendor protocol uses it inside a connector and for the machine an agent is paired from.

- Printer state has three names: `ConnectionState` with `PrinterStatus` in `Data`, `PrinterConnectionState` in `Protocol`, and `UniversalPrinterState` in the SDK. `PrinterStatus.State` is written once at creation and never updated, so `PrinterResponse.ConnectionState` always reports the initial value.
- The agent calls printers devices (`DeviceOrchestrator`, `deviceId`, `DeviceSession`).

**Recommendation.** Remove `PrinterStatus` and `ConnectionState`, or make them the persisted projection of `UniversalPrinterState` (fed by the D1 consumer). Rename device to printer in `Agent.Core`. Keep a short glossary in the docs.

### D5. No domain events

> **Status: fixed.** `Entity.Raise`, `DomainEvent` types in `Data/Events`, an `OutboxMessages` table filled by `OctaGridContext` in the same save, and `OutboxDispatcher` delivering to `IDomainEventHandler`s in order, at least once, with retries. `PrintJob`, `Printer` (`PrinterAdded`, `PrinterChanged`, `PrinterAgentChanged`, `PrinterRemoved`) and `Workspace` (`WorkspaceRenamed`) raise events. `EntityChangePublisher` derives `EntityChanged` from them, so services no longer publish directly and a message goes out only for a saved change. The context stamps each event with the saved version and signals the dispatcher (`IOutboxSignal`).

`EntityChanged` is a CRUD integration notification published after `SaveChanges`, with no outbox, so a crash between the two loses it. `DashboardsService` does not publish it at all. This is adequate for Local mode, but a server needs events that are both transactional and meaningful to the domain.

**Recommendation.** Introduce domain events raised by aggregates and dispatched through an outbox once `OctaGrid.Server` exists. Keep `EntityChanged` as a derived integration event for the client.

### D6. Printer routing is hidden in `PrintersService`

> **Status: fixed.** `PrinterRouting` (`Application/Agents`) resolves a printer's agent for a user and checks the permission in one place: `AgentOf`, `AssignedAgentOf` and `AllowedAgentsOf` replace the three near-duplicate methods on `PrintersService`, and `PrinterCommandsService` and `PrinterWatchService` use it.

`PrinterCommandsService` and `PrinterWatchService` depend on `PrintersService.GetAgentId`, `GetAgentIds` and `GetAllowedAgentIds`. These three methods are near-duplicates, and each authorizes as a side effect of resolving the agent.

**Recommendation.** Extract a domain service (for example `PrinterRouting`) that resolves a printer's agent and checks the permission in one place.

### D7. Primitive obsession

> **Status: not planned.** Value objects are used where a rule lives in the value (`PrinterSecrets`). Strongly typed ids would touch every entity, configuration, service, test and the `Protocol` contract, for protection that named arguments, small services and the tests already give. Reconsider if an id mix-up reaches a bug, or when `OctaGrid.Server` adds a large API surface.

Every identifier is a `Guid` (for example the printer-to-agent map is `IReadOnlyDictionary<Guid, Guid>`), so ids of different entities can be swapped without a compiler error. `ConnectorId` is a `string`; settings are `Dictionary<string, string>`; `ConfigJson` and `ProtectedSecrets` are plain strings.

**Recommendation.** Use strongly typed ids and small value objects inside `Application` and `Data`. Leave `Protocol` unchanged unless an explicit compatibility decision is made.

### D8. Account concept missing

`PairingCode.AccountId` refers to an entity that does not exist, and the [commercial model](ROADMAP.md#commercial-model) limits printers, agents and workspaces per account. See also M4 in the architecture review.

**Recommendation.** Add an `Account` aggregate to the identity context before pairing and per-account limits are implemented, keeping billing code separable.

### D9. Workspace list returns the membership version

> **Status: fixed.** `GetList` projects the workspace's version; covered by `WorkspacesServiceTests`.

`WorkspacesService.GetList` projects `uw.Version`, which is the version of the `WorkspaceMember` row, into `WorkspaceResponse.Version`. `Update` returns `workspace.Version`. Once `ETag`/`If-Match` is backed by `Entity.Version`, the list would hand out the wrong concurrency token.

**Recommendation.** Project `uw.Workspace.Version`, with a test.

## Not recommended

- **A separate domain project.** The EF entities can carry behaviour where they are; the deployment-driven split already provides the boundaries that matter.
- **CQRS frameworks or a mediator.** The services are small and explicit; a mediator would add indirection without solving a current problem.
- **Event sourcing.** Persisted domain events with an outbox (D1, D5) cover the roadmap without it.

## Suggested order

1. D9 (a one-line fix with a test).
2. D1 and D5 together: `PrintJob`, domain events, outbox design. They unblock metrics and notifications.
3. D2 and D3: move invariants into entities while declaring aggregates.
4. D4 and D6: language clean-up and routing extraction, opportunistically.
5. D7 and D8 before `OctaGrid.Server` starts.
