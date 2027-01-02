# Development reference

## Solution map and dependency rules

See [architecture boundaries](../AGENTS.md#architecture-boundaries) for the dependency diagram and allowed references.

| Project | Owns |
|---|---|
| `OctaGrid.Extensions.Models` | Model types connectors and the app share: connector descriptors and settings, printer telemetry, print files, `ConsoleCommandRules`, and the `AppException` family. **Dependency-free and WASM-safe.** Packable SDK package. |
| `OctaGrid.Protocol` | The app's wire contract: request/response DTOs and messages between client, server and agent, including the agent message set (`AgentLink/`: requests, replies, notifications, envelopes, handshake). Depends only on `Extensions.Models`. WASM-safe. Not needed by extensions. |
| `OctaGrid.Extensions.Abstractions` | Connector runtime interfaces (`IConnector`, `IPrinterSession`, capabilities). Agent-side only. References `Extensions.Models`, not `Protocol`. Packable SDK package. |
| `OctaGrid.PrintFiles` | Reads what slicers record in print files (3MF details, plates, thumbnails). Streams and bytes only; depends only on `Extensions.Models`. The content is untrusted, so every read is bounded (`PrintFileLimits`). Not an SDK package. |
| `OctaGrid.Data` | EF Core entities (`Models/`), `IEntityTypeConfiguration` classes (`Configurations/`), `OctaGridContext`. Provider-neutral. |
| `OctaGrid.Data.Sqlite` | SQLite provider for `OctaGridContext`: registration, pragmas, migrations. Referenced by `Client.Local` only. |
| `OctaGrid.Application` | Business logic (`Services/`), FluentValidation validators (`Validation/`), the backend's way to reach agents (`Agents/IAgentLink`) and the services that use it (`PrinterCommandsService`, `ExtensionsService`, `AgentProfilesService`). Also the file library (`LibraryService`, `Library/`: thumbnails of added files are scaled down to 512 px where possible) and the print history (`PrintHistoryService`, `PrintHistory/`: pictures of what was printed, scaled down with SkiaSharp). Transport-agnostic. |
| `OctaGrid.Agent.Core` | Connector registry (`Connectors/`), extension loader/installer/manager (`Extensions/`), `PrinterOrchestrator`, `AgentWorker`, and the agent's side of the link (`Link/`: `AgentRequestDispatcher`, `AgentNotificationHub`, `AgentUploads`). No UI, no EF. |
| `OctaGrid.Agent.Hosting` | Agent composition (`AddOctaGridAgent`): built-in connectors, extension manager, `AgentWorker`. Shared by every process that runs an agent. No UI, no EF, no client assemblies. |
| `OctaGrid.Client.Contracts` | `I*Client` interfaces the UI talks to. The seam between UI and "where the backend lives". |
| `OctaGrid.Client.Local` | In-process implementation of the contracts: DI wiring and the adapters between the UI contracts, `Application` and the in-process agent. Uses `Data.Sqlite` and `Agent.Hosting`. |
| `OctaGrid.Client` | Avalonia UI: views, ViewModels, controls, styles, design-time data. Platform-neutral. |
| `OctaGrid.Client.Desktop` | Windows host: `Program.cs`, logging, settings file, updates, credential manager, MSIX, and the slicer inbox with its local HTTP listener. |
| `src/Connectors/*` | Built-in connectors (BambuLab MQTT/FTPS, Moonraker). Reference only Abstractions (+ Models) and `PrintFiles`. |

## Connectors and extensions

- **Naming:** an *extension* is the installable unit (manifest, install, trust, enable; `Extension*` types, Settings > Extensions, the `OctaGrid.Extensions.*` SDK). A *connector* is what an extension provides: the printer integration (`IConnector`, `Connector*` types, `Printer.ConnectorId`). Extensions that ship with the app are *built-in*. Do not use the two words interchangeably.
- Built-in connectors stay in `src/Connectors/*` and may reference only `Extensions.Abstractions` (and `Extensions.Models`), plus `PrintFiles` for reading print files. Only `Agent.Hosting` references them. Descriptor/settings-schema types live in `Extensions.Models`; runtime interfaces in `Extensions.Abstractions`. Connector code never runs in the client.
- One version line: the SDK is released with the app (single `version.json`). Extension manifests declare a host version range. See [docs/EXTENSIONS.md](EXTENSIONS.md) and [docs/VERSIONING.md](VERSIONING.md).
- Developer-folder extensions load only when the agent's host allows it (`IDeveloperModePolicy`, refusing when none is registered). Users can turn Debug logging on, so `LogDebug` follows the same no-secrets rule as every other level.

## Testing

- xunit v3; test projects mirror source projects in `tests/`. Fix bugs by writing the failing test first.
- **When to write a test:** by what a failure costs, not by coverage. Test behaviour at a seam (the public outcome of a boundary), not how the code inside is arranged. Always test: bug fixes, authorization (a `RoleEnforcementTests` row per user-callable service method), validation and bounds of anything sent to a printer, wire contracts, parsers and state machines (with recorded printer payloads, never invented ones), and failure paths (offline, timeout, bad credentials). Usually do not test: property forwarding, DI registration (`LocalModeCompositionTests` covers wiring), XAML layout and styling, simple ViewModel setters (test commands and state transitions), private helpers (go through the public behaviour). Merge tests that assert the same behaviour into one `[Theory]`. A test that fails on a refactor with no behaviour change is rewritten or deleted in that change; in a bug fix or review finding, a failing existing test is a regression until shown otherwise, so ask before changing it.
- `Application.Tests`: real `OctaGridContext` on in-memory SQLite, no mocks of EF, configured with `UseOctaGridSqlite` (never bare `UseSqlite`, which misses the app's SQLite model: timestamps stored as UTC ticks). `Agent.Core.Tests`: hand-written fakes in `Fakes.cs`. `Client.Tests`: headless Avalonia via `HeadlessUi`; tests touching `App.Services` belong to the `Ui` collection (no parallelism). `Connectors.Tests`: parse/state logic with recorded payloads, no live printers. `Protocol.Tests`: wire-contract tests (wire names, JSON round trips). `Architecture.Tests`: solution-wide rules read from the project files; it mirrors no source project. `Data`, `Client.Local` and `Agent.Hosting` have no test project of their own: aggregates are tested in `Application.Tests`, Local-mode wiring and startup in `Client.Desktop.Tests`.
- Tests are deterministic: no real network, no sleeps (use fakes/`TimeProvider`/awaitable signals), no dependence on the developer's `%AppData%`.
- Naming: `Method_Scenario_ExpectedResult` or a descriptive sentence; one behaviour per test; arrange/act/assert.

## Claude Code hooks

`.claude/settings.json` enforces rules agents forget (scripts in `.claude/hooks/`): `.axaml` files are formatted with `dotnet xstyler` after each edit; files under `Migrations/` other than `InitialCreate` and the snapshot, and direct `migrations add` commands naming another migration in Bash or PowerShell, are blocked; changing existing package versions in `Directory.Packages.props` and any edit to `version.json` are blocked unless the branch name contains `release` (or `OCTAGRID_RELEASE=1`); on stop, a quiet `dotnet build OctaGrid.slnx` runs once and hands back any warnings or errors.
The hooks run with `pwsh` (PowerShell 7) on every platform; on Windows install it with `winget install Microsoft.PowerShell`. Without `pwsh` a hook cannot start and Claude Code lets the action through unchecked ("A hook gave no usable answer"), so the guards silently stop working. Off Windows the stop build leaves out the `net*-windows` projects, which cannot build there.
