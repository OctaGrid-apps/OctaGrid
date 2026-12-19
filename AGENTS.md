# AGENTS.md

Guidance for AI coding agents working in this repository. Keep it short and factual: add a rule only when it prevents a real mistake, and update it in the same change that makes it stale.

## Project

OctaGrid is a cross-platform dashboard for monitoring and controlling 3D printers. Stack: **.NET 11, C# (latest), Avalonia 12, CommunityToolkit.Mvvm, EF Core (SQLite), xunit v3**.

- **Status: pre-alpha.** Local mode only: the Avalonia client hosts an in-process agent and a SQLite database. Windows is the only shipped platform.
- **Planned (architecture must not block it):** a separate Agent app (Windows/Linux/Docker) plus an ASP.NET Core server, client↔server over SignalR and telemetry over WebRTC; third-party connector extensions; Linux/macOS/WASM clients (WASM is Remote-mode only). **Local mode must keep working.**
- AI/MCP features inside the product are a later step, not current work: do not build them or add hooks for them yet.
- Use the words in [docs/GLOSSARY.md](docs/GLOSSARY.md) for what they name: a printer is never a "device", and its state is a `UniversalPrinterState` everywhere.

## Solution map and dependency rules

```text
Client.Desktop ──► Client ──► Client.Contracts ──► Protocol ──► Extensions.Models
      │                              ▲
      └────────► Client.Local ───────┘      Client.Local ──► Application ──► Data ──► Extensions.Models
                                            Client.Local ──► Data.Sqlite ──► Data
                                            Client.Local ──► Agent.Hosting ──► Agent.Core ──► Extensions.Abstractions ──► Extensions.Models
                                                                   └──► Connectors.* (built-in) ──► Extensions.Abstractions, PrintFiles
                                                                                  PrintFiles ──► Extensions.Models
                                            Application ──► PrintFiles
```

| Project | Owns |
|---|---|
| `OctaGrid.Extensions.Models` | Model types connectors and the app share: connector descriptors and settings, printer telemetry, print files, `ConsoleCommandRules`, and the `AppException` family. **Dependency-free and WASM-safe.** Packable SDK package. |
| `OctaGrid.Protocol` | The app's wire contract: request/response DTOs and messages between client, server and agent, including the agent message set (`AgentLink/`: requests, replies, notifications, envelopes, handshake). Depends only on `Extensions.Models`. WASM-safe. Not needed by extensions. |
| `OctaGrid.Extensions.Abstractions` | Connector runtime interfaces (`IConnector`, `IPrinterSession`, capabilities). Agent-side only. References `Extensions.Models`, not `Protocol`. Packable SDK package. |
| `OctaGrid.PrintFiles` | Reads what slicers record in print files (3MF details, plates, thumbnails). Streams and bytes only; depends only on `Extensions.Models`. The content is untrusted, so every read is bounded (`PrintFileLimits`). Not an SDK package. |
| `OctaGrid.Data` | EF Core entities (`Models/`), `IEntityTypeConfiguration` classes (`Configurations/`), `OctaGridContext`. Provider-neutral. |
| `OctaGrid.Data.Sqlite` | SQLite provider for `OctaGridContext`: registration, pragmas, migrations. Referenced by `Client.Local` only. |
| `OctaGrid.Application` | Business logic (`Services/`), FluentValidation validators (`Validation/`), the backend's way to reach agents (`Agents/IAgentLink`) and the services that use it (`PrinterCommandsService`, `ExtensionsService`, `AgentProfilesService`). Also the file library (`LibraryService`, `Library/`) and the print history (`PrintHistoryService`, `PrintHistory/`: pictures of what was printed, scaled down with SkiaSharp). Transport-agnostic. |
| `OctaGrid.Agent.Core` | Connector registry (`Connectors/`), extension loader/installer/manager (`Extensions/`), `PrinterOrchestrator`, `AgentWorker`, and the agent's side of the link (`Link/`: `AgentRequestDispatcher`, `AgentNotificationHub`, `AgentUploads`). No UI, no EF. |
| `OctaGrid.Agent.Hosting` | Agent composition (`AddOctaGridAgent`): built-in connectors, extension manager, `AgentWorker`. Shared by every process that runs an agent. No UI, no EF, no client assemblies. |
| `OctaGrid.Client.Contracts` | `I*Client` interfaces the UI talks to. The seam between UI and "where the backend lives". |
| `OctaGrid.Client.Local` | In-process implementation of the contracts: DI wiring and the adapters between the UI contracts, `Application` and the in-process agent. Uses `Data.Sqlite` and `Agent.Hosting`. |
| `OctaGrid.Client` | Avalonia UI: views, ViewModels, controls, styles, design-time data. Platform-neutral. |
| `OctaGrid.Client.Desktop` | Windows host: `Program.cs`, logging, settings file, updates, credential manager, MSIX. |
| `src/Connectors/*` | Built-in connectors (BambuLab MQTT/FTPS, Moonraker). Reference only Abstractions (+ Models) and `PrintFiles`. |

Rules:
- **Never** let `Client`/`Client.Contracts` reference `Application`, `Data` or `Agent.Core`. The UI sees only Contracts + Protocol, so a Remote implementation (`Client.Remote`) can replace `Client.Local` without touching views.
- Never hard-code connector types or in-process assumptions in shared code; go through `ConnectorRegistry` and descriptors.
- The backend reaches an agent **only** through `IAgentLink`, with `Protocol/AgentLink` messages. What is sent, to which agent and for which user is decided in `Application` services; `Client.Local` adapters only forward to them as the local user (`LocalCalls`) and never call `IAgentLink` for a user's request themselves. Nothing outside `Agent.Core`/`Agent.Hosting` calls `AgentWorker` (Local mode holds it only to stop it on exit). The agent gets its printers pushed (`ApplyPrinterProfilesRequest`); it never reads the database. A printer has one agent (`Printer.AgentId`, null until assigned) and its commands go to that agent; find it for a user only through `PrinterRouting`, which also checks the permission, and never send a printer command to an agent picked any other way. Local mode's in-process agent is an ordinary `Agent` row, provisioned at startup (`LocalAgent`). File content crosses the link as an upload (`AgentLinkUploads.UploadAsync`), never as a path or a stream. A link lets requests through only after `AgentHandshake` accepted the agent, and an agent it cannot reach fails as `AgentUnavailableException`, never `NotFoundException`. Agents get their printers again after a saved change through the outbox (`AgentProfilesPublisher`); a host pushes only when an agent connects. A push that fails does not fail the event: it goes to `AgentProfileRetries`, which every host runs next to `OutboxDispatcher` (like `LibraryContentRetries`, a `BackgroundRetries`). Read notifications from an `IAgentLink.Subscribe` channel: events keep every message, telemetry keeps only the latest snapshot of each printer.
- Extensions belong to an agent: every `IExtensionsClient` call names the agent, and the UI picks it from `AgentDirectory`. Resolve a printer's connector capabilities using its assigned agent and connector id (`ConnectorCatalog.Find(agentId, connectorId)`); the merged `ConnectorCatalog.Connectors` is only for lists that do not depend on an agent. Contracts carry file content as a `Stream` the client opened, never a client file path (WASM has none); only the developer folder is a path, on the agent's machine.
- Platform-specific code (Mica, file pickers, launchers, WebView, credential storage) lives behind an interface in `Client` and is implemented in a host project. No `#if` in shared code.
- New cross-boundary types go in `Protocol`, never EF entities. A type a connector also produces or consumes goes in `Extensions.Models`; `Extensions.Abstractions` and connectors must not reference `Protocol`.
- `Architecture.Tests` (`DependencyRuleTests`) checks these reference rules against the project files. A change to the map above changes its rules in the same change.

## Commands

```powershell
dotnet build OctaGrid.slnx                                  # warnings are errors (Directory.Build.props), except NuGet advisories
dotnet test --solution OctaGrid.slnx                        # xunit v3 on Microsoft.Testing.Platform (see global.json)
dotnet test --project tests/OctaGrid.Application.Tests      # one project; use xunit v3's --filter-* options to narrow
dotnet run --project src/OctaGrid.Client/OctaGrid.Client.Desktop/OctaGrid.Client.Desktop.csproj
dotnet tool restore                                         # dotnet-ef, xstyler (XAML formatter), nbgv, dotnet-outdated, vpk
```

CI (`.github/workflows/ci.yml`) restores, builds Release and tests the solution on Windows, and validates the PR title. Before finishing a task, build and run the tests of every project you touched (plus dependents); for a bug fix or review finding, build and test the whole solution. Off Windows, every whole-solution build or test, including those `CLAUDE.md` asks for, leaves out the `net*-windows` projects, which cannot build there (`.claude/hooks/stop-build.ps1` shows how to filter them); say in your summary that they were not built or tested.

## C# conventions

`.editorconfig` is authoritative (LF endings, 4-space indent, 2 for XML/XAML/JSON). Highlights:
- File-scoped namespaces, braces always, `var` everywhere, nullable enabled, **no primary constructors**, private/internal fields `_camelCase`, constants and `static readonly` PascalCase.
- All I/O is `async` and takes a `CancellationToken`; no `.Result`/`.Wait()`; no `async void` except event handlers.
- Logging: inject `ILogger<T>`; use **message templates** (`"Created {DashboardId}"`), never string interpolation; never log secrets, tokens, pairing codes or passwords. Optional loggers default to `NullLogger<T>.Instance`, as in existing services.
- Dependency injection via constructors only. No service locator outside composition roots (`App.Services` is for the UI composition layer, not for logic).
- `Client.Contracts` interfaces are named `I*Client`, and their methods that return a `Task` end in `Async`.
- Prefer immutable records for DTOs/messages; `IReadOnlyList<T>` for returned collections; `TimeProvider` for time in testable code; `DateTimeOffset`, never local `DateTime`.
- Public API of `Extensions.Models`, `Extensions.Abstractions` and `Protocol` is a compatibility surface: **additive changes only** (new optional members, new enum values at the end). Breaking changes need a MAJOR bump and an explicit decision. Document every public member; the build fails on a missing doc comment (CS1591) in these projects. Their public API is recorded in `PublicAPI.Shipped.txt`/`PublicAPI.Unshipped.txt` (PublicApiAnalyzers): a new member goes in `Unshipped` (the RS0016 build error gives the exact line), and a removed or changed line in `Shipped` is a breaking change.
- **Pre-alpha API policy:** until the first release, `AgentProtocol.Version` stays 1, and lines may be removed from `PublicAPI.Shipped.txt` (with the members they name) without a version bump or `[Obsolete]` shim: no agent, extension or package is out there to break. The PublicAPI files are still kept exact, because the build checks them. From the first release on, the compatibility rules above apply.
- Comments: see [Code comments](#code-comments). Do not leave dead code.

## Code comments

- No comments by default. First make the code self-explanatory: clear names, small functions, types, structure.
- Comment only what the code cannot say: rationale, constraints, invariants, trade-offs, assumptions, external-API quirks, concurrency requirements, security or compliance rules, a deliberate workaround. Explain *why*, never *what*.
- Do not state a fact (performance, correctness, compatibility, security, business rule) that the code, tests, docs or the user did not establish.
- A change updates or removes the comments it makes stale, and never leaves one that contradicts the code. Keep useful existing comments unless they are wrong, redundant or obsolete.
- Follow the file's existing comment language, spelling and style.
- Public members of `Extensions.Models`, `Extensions.Abstractions` and `Protocol` get XML doc comments (required above) covering parameters, return value, exceptions, side effects and limits. Elsewhere, document public members only when that adds something the signature does not say.
- Never write a guess as fact. Report open questions and later work to the user instead of leaving a `TODO`; one that does belong in the code is a `TODO(owner): concrete action` that gives its reason.
- No "AI-generated", "Generated by ..." or filler comments.

## MVVM and UI (Avalonia)

- ViewModels live in `OctaGrid.Client/ViewModels/<Area>/`, derive from `ViewModelBase` (`ObservableObject`) and use CommunityToolkit source generators with **partial properties**: `[ObservableProperty] public partial string Name { get; set; }` (not backing fields), `[RelayCommand]`, `[NotifyPropertyChangedFor]`, `[NotifyCanExecuteChangedFor]`.
- ViewModels talk to the backend **only** through `Client.Contracts` interfaces and exchange `Protocol` DTOs. No `Window`, `Control`, `Dispatcher` or file-system access in ViewModels; use `IDialogParticipant<T>` for dialogs, `INotificationService` for toasts, injected services for everything else.
- Every command that does I/O is async, disables itself while busy (`IsBusy`/`CanExecute`), catches `AppException` and reports it to the user, and logs unexpected exceptions. Never swallow exceptions silently.
- Views: set `x:DataType` on views and every `DataTemplate` (compiled bindings). Code-behind only for view-only concerns (focus, animation, drag/drop). No business logic.
- Background work a mode needs for the app's lifetime is an `IClientRuntime`, started and stopped only by `ClientRuntimeHost`; the app awaits its stop before the main window closes, and a runtime releases what it holds (the agent's printer sessions) in a `finally`, also when it failed.
- Register ViewModels as transient and long-lived services as singletons in the composition root (`App.axaml.cs`, `Client.Local/DependencyInjection.cs`, `Program.cs`). Backend services are registered once, in `AddOctaGridApplication` (`Application/DependencyInjection.cs`), which every backend host calls.
- Styling: use the tokens and style classes in `Styles/` and follow [docs/SPACING.md](docs/SPACING.md) (4px grid, semantic `Gap.*` tokens, parent owns spacing) and [docs/TYPOGRAPHY.md](docs/TYPOGRAPHY.md). No magic numbers or hard-coded colours in views. Support light/dark and both backdrops: the single theme (`OctaGridTheme`) is translucent for Mica, and `SolidBackdrop` is layered over it when transparency effects are off or unavailable. Format XAML with `dotnet xstyler`.
- Icons are Fluent UI System Icons through `BeardVis.Iconify`, drawn by `IconifyPathIcon` (a `PathIcon`, so the shape fills the icon size and `PathIcon` styles apply): `<iconify:IconifyPathIcon Icon="{x:Static iconify:Fluent.Add20Regular}" />` (always the 20px variant). Where a geometry is needed (a style setter, a control's `Icon`), use `{iconify:IconifyGeometry {x:Static iconify:Fluent.Add20Regular}}`. Add each new key to `IconifyIcons` in `OctaGrid.Client.csproj`. No hand-copied SVG path data.
- What the user may not do is hidden, not disabled: bind `IsVisible` to `WorkspacePermissions` (`Permissions.CanControlPrint`, ...), which view models take as an optional constructor parameter and expose as `Permissions`. Never test a role name in the client; the backend check is the one that counts.
- Every user-visible async state needs loading, empty and error presentation. Keep controls usable by keyboard and screen reader (`AutomationProperties.Name` on icon-only buttons).
- Keep `DesignTime/` data in sync when a Contracts interface changes (`DesignOctaGridClient`).

## Application layer, data and errors

- Services in `Application/Services` take the acting `userId` and **authorize inside the service** with `WorkspaceAccess.Require(userId, workspaceId, Permission.X, ...)`, because the same service will back a server. Ask for a `Permission`, never for a `Role`: what each role may do is decided only in `Authorization/RolePermissions.cs`. A new service method a user can call gets a row in `RoleEnforcementTests`. Validate input with a FluentValidation validator, then act.
- Failures are `AppException` subclasses from `Extensions.Models/Exceptions` (`NotFound`, `Validation`, `Authentication`). They carry `TypeUri`/`Title` so the future server can map them to RFC 9457 `application/problem+json` without a rewrite. Do not return error codes or `null` for failures, and do not throw bare `Exception`/`InvalidOperationException` for expected conditions.
- Entities derive from `Entity` (`Id`, `CreatedAt`, `UpdatedAt`, `Version` optimistic-concurrency token rotated in `OctaGridContext`). Configure them in `IEntityTypeConfiguration` classes, not attributes. A part of an aggregate kept in its own table under its root's id (`PrinterStatus`, `AgentStatus`) is an owned type (`OwnsOne` in the root's configuration), not an `Entity`: it is loaded with the root and has no version of its own. Keep queries provider-neutral (SQLite today, PostgreSQL later): no raw SQL in services; use `AsNoTracking()` for reads, project to DTOs, avoid N+1 (`Include`/projection), pass the `CancellationToken`.
- Aggregates: `Workspace` (members, dashboards and their widgets), `Library` (folder tree), `LibraryFile`, `Printer` (status), `Agent` (status), `PrintJob`, `PrintPicture`, `PrintStart`, `LibraryFileCopy`, `User` (external logins). Between aggregates refer by id only, with no navigation property (`HasOne<T>().WithMany()`). Change `Workspace`, `Dashboard`, `WorkspaceMember`, `Library`, `LibraryFile`, `Printer` and `User` through their methods and factories (private setters); a rule that spans an aggregate belongs on its root, not in a service. Factories assign ids, so several new entities can be tracked at once. Load the workspace with `Include` to change its dashboard list or members: that rotates the workspace's `Version`, which is what stops two such changes made at the same time from both saving.
- Domain events: an aggregate records a fact with `Entity.Raise` (types in `Data/Events`, listed on `DomainEvent` with a stored name that never changes). `OctaGridContext` moves raised events into `OutboxMessages` in the same save; `OutboxDispatcher` delivers them after commit, in order and at least once, to `IDomainEventHandler`s. Never publish from inside an aggregate or before the save. Services do not publish `EntityChanged` themselves: `EntityChangePublisher` derives it from the saved events, with the version the change was saved with. The context signals the dispatcher after a save that wrote events (`IOutboxSignal`). A printer's kept status and its print jobs follow the `PrinterStateChanged` notifications agents send (`PrinterStateRecorder` → `PrinterStateService` → `Printer.ObserveState`, `PrintJob.Follow`). Its status also keeps which changed actions the printer left out (`PrinterActionsOffered` → `Printer.ObserveOfferedActions`); `MissingPrinterActionsExpiry`, which every host runs, forgets them after 30 online days.
- **Pre-alpha DB policy:** do **not** add new EF migrations. When entities/configurations change, delete and regenerate the single `InitialCreate` migration and snapshot in `Data.Sqlite/Migrations` (`dotnet ef migrations ...` with `--project src/OctaGrid.Data.Sqlite`). Do not add detection, backup or auto-recreate code; the developer deletes the old `octagrid.db` manually. From the first stable release on, use normal additive migrations.
- Library file content lives outside the database, behind `ILibraryFileStore`, under ids only: a user's file name never becomes part of a path. Delete content from a `LibraryFileDeleted` handler, never before the row is gone, and never sweep files the database does not know (a new database would delete the whole library). A delete that fails does not fail the event, which would hold up the outbox: the handler passes it to `LibraryContentRetries` (in memory, so a restart forgets it), which every host runs next to `OutboxDispatcher`. Print pictures follow the same rules behind `IPrintPictureStore`: their images are deleted from a `PrintPictureDeleted` handler, with `PrintPictureRemovalRetries`, and pictures are removed only by `PrintPictureExpiry`, by each workspace's retention (`IPrintHistoryLimits`, unlimited unless a host registers its own) and, whatever the retention, those no job shows once `UnshownGrace` has passed since a job last took them, and with the ended jobs a user deletes from the history (`PrintHistoryService`, never a running job). Expiry never removes a job. A handler never waits on a printer or an agent, which would stall the outbox for every later event: the `PrintJobStarted` handler only queues the capture in `PrintPictureCaptures`, which takes it off the outbox with a time limit and hands failures to `PrintPictureRetries`; every host runs these, `PrintPictureRemovalRetries` and `PrintPictureExpiry`. A started job's file details are read the same way (`PrintJobFileDetailsReads`, `PrintJobFileDetailsRetries`); such queues derive from `BackgroundQueue`.
- Secrets (access codes, API keys, tokens) are never stored in plain text or logged. Printer credentials are encrypted in the database (`ISecretProtector`); the key comes from the host (`ISecretKeySource`) and lives in the OS credential store where available, never in the database. Saved secrets are handed out only for the printer's own connector (`PrinterSecretStore.ReadSavedAsync`), whatever the client sends. The one way they leave in plain text is a printer export the user asked to include them in, which needs `Permission.ExportPrinterSecrets` (`PrinterProfileFilesService`).
- The backend keeps no passwords: signing in belongs to an identity provider (bundled, Keycloak, Entra ID), reached only through standard OIDC so it can be replaced. A host maps the provider's token to an `ExternalIdentity` (issuer + stable subject), and `UserProvisioning` finds or creates the user by that login; Local mode does the same with its fixed `LocalUser`. Services take the OctaGrid user id; never key data on a provider's id or on email, and keep workspace roles in OctaGrid, not in the provider.

## Future server and REST API (when `OctaGrid.Server` is added)

Not present today; design new contracts so this is a thin layer, not a rewrite.
- ASP.NET Core with Minimal APIs (or controllers) over `Application` services; OpenAPI generated; endpoints return `Protocol` DTOs, never entities. `Program.cs` stays small: extension methods per feature.
- REST: plural-noun resources (`/api/v1/workspaces/{id}/dashboards`), correct verbs and status codes (`201` + `Location`, `204`, `404`, `409`, `422`), `application/problem+json` errors, URL-segment API versioning, cursor/offset pagination with `GetXxxQuery` objects, optimistic concurrency via `ETag`/`If-Match` backed by `Entity.Version`, idempotency for retried commands.
- AuthN/Z: tenant (workspace) scoping enforced server-side on every request; device-code style one-time **pairing code** for headless agents; HTTPS only; rate limits; per-account limits (printers/agents/workspaces) must be enforceable but disabled in self-hosted builds, and billing code stays separable from the open-source core.
- Real-time: strongly typed SignalR hubs for client↔agent messages, WebRTC for telemetry. Keep message types transport-agnostic in `Protocol`.
- Agent messages (`Protocol/AgentLink`): every request derives from `AgentRequest<TReply>`, and every request, reply and notification is listed on its base type with a `JsonDerivedType` wire name. Wire names never change or get reused. A new message needs its wire name, a sample in `AgentMessageSamples` and its name in the expected list in `AgentMessageSetTests`. Messages that carry secrets (`ApplyPrinterProfilesRequest`, `TestConnectionRequest`) are never logged.
- JSON: every transport writes `Protocol` types with `ProtocolJson.Options` (source-generated, web defaults), never reflection-based options, so they keep working trimmed and on WASM. A type a transport sends on its own gets a `[JsonSerializable]` in `ProtocolJsonContext`; a new client/server DTO gets a sample in `ClientDtoSamples`. Enum converters are the generic `JsonStringEnumConverter<T>`. `Protocol.Tests` runs with reflection serialization off, which is what proves it.
- Version compatibility: client, agent and extensions update independently. Connect with a version handshake and show an "update required" state instead of failing; disable incompatible extensions rather than crashing.
- Observability: structured logs, OpenTelemetry, health checks (`/health/live`, `/health/ready`).

## Connectors and extensions

- **Naming:** an *extension* is the installable unit (manifest, install, trust, enable; `Extension*` types, Settings > Extensions, the `OctaGrid.Extensions.*` SDK). A *connector* is what an extension provides: the printer integration (`IConnector`, `Connector*` types, `Printer.ConnectorId`). Extensions that ship with the app are *built-in*. Do not use the two words interchangeably.
- Built-in connectors stay in `src/Connectors/*` and may reference only `Extensions.Abstractions` (and `Extensions.Models`), plus `PrintFiles` for reading print files. Only `Agent.Hosting` references them. Descriptor/settings-schema types live in `Extensions.Models`; runtime interfaces in `Extensions.Abstractions`. Connector code never runs in the client.
- One version line: the SDK is released with the app (single `version.json`). Extension manifests declare a host version range. See [docs/EXTENSIONS.md](docs/EXTENSIONS.md) and [docs/VERSIONING.md](docs/VERSIONING.md).
- Developer-folder extensions load only when the agent's host allows it (`IDeveloperModePolicy`, refusing when none is registered). Users can turn Debug logging on, so `LogDebug` follows the same no-secrets rule as every other level.
- Printer commands are physical actions. Anything destructive or user-scripted (custom commands) must be gated (Expert mode, confirmation) and respect the safety disclaimer. Validate and bound every value sent to a printer. A command succeeds only when a session that supports it took it: a printer without a session fails with `NotFoundException`, a connector without the capability with `ValidationException`, never a silent no-op.
- NuGet publishing of the SDK packages is on hold; do not run or modify the publish workflow without being asked.

## Testing

- xunit v3; test projects mirror source projects in `tests/`. Fix bugs by writing the failing test first.
- **When to write a test:** by what a failure costs, not by coverage. Test behaviour at a seam (the public outcome of a boundary), not how the code inside is arranged. Always test: bug fixes, authorization (a `RoleEnforcementTests` row per user-callable service method), validation and bounds of anything sent to a printer, wire contracts, parsers and state machines (with recorded printer payloads, never invented ones), and failure paths (offline, timeout, bad credentials). Usually do not test: property forwarding, DI registration (`LocalModeCompositionTests` covers wiring), XAML layout and styling, simple ViewModel setters (test commands and state transitions), private helpers (go through the public behaviour). Merge tests that assert the same behaviour into one `[Theory]`. A test that fails on a refactor with no behaviour change is rewritten or deleted in that change; in a bug fix or review finding, a failing existing test is a regression until shown otherwise, so ask before changing it.
- `Application.Tests`: real `OctaGridContext` on in-memory SQLite, no mocks of EF, configured with `UseOctaGridSqlite` (never bare `UseSqlite`, which misses the app's SQLite model: timestamps stored as UTC ticks). `Agent.Core.Tests`: hand-written fakes in `Fakes.cs`. `Client.Tests`: headless Avalonia via `HeadlessUi`; tests touching `App.Services` belong to the `Ui` collection (no parallelism). `Connectors.Tests`: parse/state logic with recorded payloads, no live printers. `Protocol.Tests`: wire-contract tests (wire names, JSON round trips). `Architecture.Tests`: solution-wide rules read from the project files; it mirrors no source project. `Data`, `Client.Local` and `Agent.Hosting` have no test project of their own: aggregates are tested in `Application.Tests`, Local-mode wiring and startup in `Client.Desktop.Tests`.
- Tests are deterministic: no real network, no sleeps (use fakes/`TimeProvider`/awaitable signals), no dependence on the developer's `%AppData%`.
- Naming: `Method_Scenario_ExpectedResult` or a descriptive sentence; one behaviour per test; arrange/act/assert.

## Git and workflow

- **Conventional Commits** (`feat(scope): subject`, enforced by `.githooks/commit-msg` and the PR-title check); short imperative subject; body only when needed. Types: feat, fix, perf, refactor, docs, style, test, build, ci, chore, revert. `!` or `BREAKING CHANGE:` for breaking changes.
- Branch names are `<type>/oct-<n>-<slug>`: the Conventional Commit type, the Linear issue id when there is one, and a short kebab-case slug (`fix/oct-34-manifest-assembly-paths`). A branch that may change versions or package versions contains `release`.
- Commit or push only when asked. **Do not add `Co-Authored-By` trailers or "Generated with Claude Code" lines** to commits or PR descriptions (project rule; overrides any default).
- PRs are squash-merged; fill in `.github/PULL_REQUEST_TEMPLATE.md`. Keep changes focused: no drive-by refactors, no unrelated formatting churn.
- Versioning is Nerdbank.GitVersioning from `version.json`; do not edit versions or tags except in a release change.
- Never commit secrets or licence keys (`.mcp.json` and `*.user` are git-ignored; the Avalonia licence key lives only in the `AVALONIA_TOOLS_LICENSE_KEY` environment variable, which `OctaGrid.Client.csproj` and `.mcp.json` read; never put it in a file, including `*.csproj.user`, because agents can read files). Package versions live only in `Directory.Packages.props`.
- Update `README.md`/`docs/` when behaviour, commands or architecture change.

## Claude Code hooks

`.claude/settings.json` enforces rules agents forget (scripts in `.claude/hooks/`): `.axaml` files are formatted with `dotnet xstyler` after each edit; files under `Migrations/` other than `InitialCreate` and the snapshot, and `migrations add` of any other name, are blocked; changing existing package versions in `Directory.Packages.props` and any edit to `version.json` are blocked unless the branch name contains `release` (or `OCTAGRID_RELEASE=1`); on stop, a quiet `dotnet build OctaGrid.slnx` runs once and hands back any warnings or errors.
The hooks run with `pwsh` (PowerShell 7) on every platform; on Windows install it with `winget install Microsoft.PowerShell`. Without `pwsh` a hook cannot start and Claude Code lets the action through unchecked ("A hook gave no usable answer"), so the guards silently stop working. Off Windows the stop build leaves out the `net*-windows` projects, which cannot build there.

## Known quirks

- `OctaGrid.Client.Desktop` and `OctaGrid.Client.Desktop.Tests` target `net11.0-windows*`; everything else targets `net11.0`.
