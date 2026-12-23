# AGENTS.md

Guidance for AI coding agents working in this repository. Keep it short and factual: add a rule only when it prevents a real mistake, and update it in the same change that makes it stale.

## Project

OctaGrid is a cross-platform dashboard for monitoring and controlling 3D printers. Stack: **.NET 11, C# (latest), Avalonia 12, CommunityToolkit.Mvvm, EF Core (SQLite), xunit v3**.

- **Status: pre-alpha.** Local mode only: the Avalonia client hosts an in-process agent and a SQLite database. Windows is the only shipped platform.
- **Planned (architecture must not block it):** a separate Agent app (Windows/Linux/Docker) plus an ASP.NET Core server, client↔server↔agent messages and telemetry over SignalR, camera video over WebRTC; third-party connector extensions; Linux/macOS/WASM clients (WASM is Remote-mode only). **Local mode must keep working.**
- AI/MCP features inside the product are a later step, not current work: do not build them or add hooks for them yet.
- Use the words in [docs/GLOSSARY.md](docs/GLOSSARY.md) for what they name: a printer is never a "device", and its state is a `UniversalPrinterState` everywhere.

## Read before editing or reviewing

Read the relevant guides for every area the change touches, including dependent features.

- [Development reference](docs/DEVELOPMENT.md) for project ownership, dependency changes, connectors, extensions and tests. For extension work also read [extension rules](docs/EXTENSIONS.md).
- [Client](docs/CLIENT.md) for UI, ViewModels, client contracts and runtime lifecycle. For styling also read [spacing](docs/SPACING.md) and [typography](docs/TYPOGRAPHY.md).
- [Backend](docs/BACKEND.md) for services, authorization, EF, aggregates, outbox events, file storage, print history and identity.
- [Agent link](docs/AGENT-LINK.md) for routing, agent profiles, uploads, notifications, extension selection, wire types, JSON and future server contracts.
- [Versioning](docs/VERSIONING.md) for releases, channels and version changes.

## Delegation

The main agent owns production changes, impact analysis and final validation. Keep simple lookups, localized edits and trivial tests in the main session. Give each subagent one task, relevant paths and the expected outcome. Reuse verified findings and avoid full logs or file dumps.

- Use [researcher](docs/agents/researcher.md) for broad searches. Verify shared callers, bindings and DI registrations yourself. Investigate gaps before concluding the impact analysis.
- Use [test-writer](docs/agents/test-writer.md) for substantial tests. Delegate regression tests before fixing a bug and feature tests once the contract is settled.
- Use [code-reviewer](docs/agents/code-reviewer.md) for independent review. Keep this role separate from research, implementation and test writing.

Before and after each read-only delegation (researcher or reviewer, including fallbacks), the main agent compares `git status --short --untracked-files=all` and the staged and unstaged diffs. Check unexpected changes, including edits to already dirty files. Preserve concurrent work and report unexplained changes.

Each subagent follows its linked guide and returns results directly. Only the main agent delegates or requests independent review. When a named role is unavailable, give its guide to a fresh general-purpose subagent. If delegation is unavailable, follow the guide yourself and disclose any missing independent review.

## Bugs and review findings

1. Find the root cause. Trace callers, properties, events, bindings, DI registrations and XAML references. List dependent features. Proceed with routine shared fixes. Ask before changing contracts or behavior beyond the requested scope, explaining the impact and smallest alternative.
2. If coverage is weak, first add passing characterization tests for behavior to preserve. Before editing production code, verify that the regression test fails for the expected reason. After fixing the cause, verify it passes.
3. Keep the diff focused. Never weaken or delete tests to get a pass, suppress warnings, add warning pragmas or loosen nullability to silence the build.
4. Follow [validation](#validation). Report the cause, fix, verification, deferred work and why each dependent feature is unaffected or which test covers it.

## Independent review

After validating a feature or fix, ask a fresh `code-reviewer` to review the complete change before committing or opening a PR. Give it the intended outcome, target, exclusions and validation summary (revision or working tree, subsequent edits, platform, commands, results, omissions and new test classes run individually). Withhold implementation reasoning and prior conclusions.

Follow the [review checklist and verdicts](docs/agents/code-reviewer.md) for standalone reviews and fallback reviews too. Resolve confirmed defects and repeat affected checks. Report remaining material gaps and never call an incomplete review clean. CodeRabbit cannot substitute for independent review. For CodeRabbit findings or CLI use, follow the [review round and budget rules](docs/CODERABBIT.md).

## Architecture boundaries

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

- **Never** let `Client`/`Client.Contracts` reference `Application`, `Data` or `Agent.Core`. The UI sees only Contracts + Protocol, so a Remote implementation (`Client.Remote`) can replace `Client.Local` without touching views.
- Never hard-code connector types or in-process assumptions in shared code; go through `ConnectorRegistry` and descriptors.
- Application selects the agent through `PrinterRouting` for printer commands and uses only `IAgentLink` with Protocol messages. Local adapters forward user requests as `LocalCalls`. Agents receive profiles and never read the database. Only Agent.Core and Agent.Hosting call AgentWorker, except Local shutdown.
- Resolve connector capabilities by assigned agent and connector id. Pass file content through client contracts as streams and across the agent link as uploads. Never pass a client file path.
- Platform-specific code (Mica, file pickers, launchers, WebView, credential storage) lives behind an interface in `Client` and is implemented in a host project. No `#if` in shared code.
- New cross-boundary types go in `Protocol`, never EF entities. A type a connector also produces or consumes goes in `Extensions.Models`; `Extensions.Abstractions` and connectors must not reference `Protocol`.
- `Architecture.Tests` (`DependencyRuleTests`) checks these reference rules against the project files. A change to the map above changes its rules in the same change.

## Safety

- Authorize in Application with `WorkspaceAccess.Require` and a permission. Hide unauthorized UI actions. Never check role names outside `RolePermissions`. Add a `RoleEnforcementTests` row for each user-callable service method.
- Printer commands are physical actions. Anything destructive or user-scripted (custom commands) must be gated (Expert mode, confirmation) and respect the safety disclaimer. Validate and bound every value sent to a printer. A command succeeds only when a session that supports it took it: a printer without a session fails with `NotFoundException`, a connector without the capability with `ValidationException`, never a silent no-op.
- Bound all untrusted print file reads with `PrintFileLimits`. Store content under ids only. Delete through post-commit handlers, never sweep unknown files. Keep printer and agent I/O off the outbox dispatcher.
- Secrets (access codes, API keys, tokens) are never stored in plain text or logged. Printer credentials are encrypted in the database (`ISecretProtector`); the key comes from the host (`ISecretKeySource`) and lives in the OS credential store where available, never in the database. Saved secrets are handed out only for the printer's own connector (`PrinterSecretStore.ReadSavedAsync`), whatever the client sends. A user without `Permission.ExportPrinterSecrets` must enter or remove every saved secret before the printer's connection settings or any one secret change or are tested with other values (`SavedPrinterSecrets.RequireMayRedirect`). The one way they leave in plain text is a printer export the user asked to include them in, which needs `Permission.ExportPrinterSecrets` (`PrinterProfileFilesService`).
- A connector never sends a secret to a printer whose remembered identity changed or cannot be read. Only the user approves the new one, exactly as shown (`IPrinterIdentityTrust`, `Permission.ManagePrinters`).
- NuGet publishing of the SDK packages is on hold; do not run or modify the publish workflow without being asked.

## Validation

Build and test touched projects and their dependents before finishing. For bugs and review findings run the full sequence for your platform from the repository root. Stop on failure and report any incomplete checks. Warnings are errors except NuGet advisories.

### Windows

Run the commands from [CI](.github/workflows/ci.yml) in order.

```powershell
dotnet restore OctaGrid.slnx
dotnet build OctaGrid.slnx --configuration Release --no-restore
dotnet test --solution OctaGrid.slnx --configuration Release --no-build
```

### Linux and macOS

Use PowerShell 7 for the equivalent Release restore, build and test.

```sh
pwsh -NoProfile -File ./validate-portable.ps1
```

Always name every omitted Windows project in the final report and say it was neither built nor tested. Currently these are `OctaGrid.Client.Desktop` and `OctaGrid.Client.Desktop.Tests`.

### Other commands

Format each edited `.axaml` file with `dotnet xstyler -f "<path>"` after editing it.

```powershell
dotnet test --project tests/OctaGrid.Application.Tests      # one project; use xunit v3's --filter-* options to narrow
dotnet run --project src/OctaGrid.Client/OctaGrid.Client.Desktop/OctaGrid.Client.Desktop.csproj # Windows only
dotnet tool restore                                         # dotnet-ef, xstyler (XAML formatter), nbgv, dotnet-outdated, vpk
```

## Compatibility and migrations

Both policies switch when OctaGrid first publishes a stable version (`MAJOR.MINOR.PATCH` without a pre-release label). Pre-alpha, preview and release candidate builds do not trigger either switch.

- **Public API** covers `Extensions.Models`, `Extensions.Abstractions` and `Protocol`. Always keep PublicAPI files exact. Add new members to `PublicAPI.Unshipped.txt` using the RS0016 diagnostic. Before the first stable release keep `AgentProtocol.Version` at 1. Members and their `PublicAPI.Shipped.txt` entries may be removed together without a version bump or obsolete shim. From that release onward use additive changes (optional members, enum values at the end). Changing or removing shipped signatures requires an explicit breaking-change decision and a MAJOR bump.
- **Database**. Before the first stable release regenerate the single `InitialCreate` migration and snapshot in `Data.Sqlite/Migrations` on model changes (`dotnet ef migrations` with `--project src/OctaGrid.Data.Sqlite`). Never add another migration, detect old databases, back them up or auto-recreate them. The developer deletes the old `octagrid.db` manually. From that release onward use additive migrations and update migration guards at the transition.

## C# conventions

`.editorconfig` is authoritative (LF endings, 4-space indent, 2 for XML/XAML/JSON). Highlights:
- File-scoped namespaces, braces always, `var` everywhere, nullable enabled, **no primary constructors**, private/internal fields `_camelCase`, constants and `static readonly` PascalCase.
- All I/O is `async` and takes a `CancellationToken`; no `.Result`/`.Wait()`; no `async void` except event handlers.
- Logging: inject `ILogger<T>`; use **message templates** (`"Created {DashboardId}"`), never string interpolation; never log secrets, tokens, pairing codes or passwords. Optional loggers default to `NullLogger<T>.Instance`, as in existing services.
- Dependency injection via constructors only. No service locator outside composition roots (`App.Services` is for the UI composition layer, not for logic).
- `Client.Contracts` interfaces are named `I*Client`, and their methods that return a `Task` end in `Async`.
- Prefer immutable records for DTOs/messages; `IReadOnlyList<T>` for returned collections; `TimeProvider` for time in testable code; `DateTimeOffset`, never local `DateTime`.
- Comments: see [Code comments](#code-comments). Do not leave dead code.

## Code comments

- No comments by default. First make the code self-explanatory: clear names, small functions, types, structure.
- Comment only what the code cannot say: rationale, constraints, invariants, trade-offs, assumptions, external-API quirks, concurrency requirements, security or compliance rules, a deliberate workaround. Explain *why*, never *what*.
- Do not state a fact (performance, correctness, compatibility, security, business rule) that the code, tests, docs or the user did not establish.
- A change updates or removes the comments it makes stale, and never leaves one that contradicts the code. Keep useful existing comments unless they are wrong, redundant or obsolete.
- Follow the file's existing comment language, spelling and style.
- Public members of `Extensions.Models`, `Extensions.Abstractions` and `Protocol` require XML documentation covering parameters, return values, exceptions, side effects and limits. Missing documentation fails the build (CS1591). Elsewhere, document public members only when that adds something the signature does not say.
- Never write a guess as fact. Report open questions and later work to the user instead of leaving a `TODO`; one that does belong in the code is a `TODO(owner): concrete action` that gives its reason.
- Keep conversations, edit history and explanations to the user out of source comments. Remove commented-out code. No "AI-generated", "Generated by ..." or filler comments.

## Tests

- xunit v3; test projects mirror source projects in `tests/`. Fix bugs by writing the failing test first.
- Test observable behaviour at boundaries. Cover authorization, printer input bounds, wire contracts, parsers, state machines and failure paths. Use recorded printer payloads. For fixes, treat failing existing tests as regressions and ask before changing them.
- Tests are deterministic: no real network, no sleeps (use fakes/`TimeProvider`/awaitable signals), no dependence on the developer's `%AppData%`.

## Git and workflow

- **Conventional Commits** (`feat(scope): subject`, enforced by `.githooks/commit-msg` and the PR-title check); short imperative subject; body only when needed. Types: feat, fix, perf, refactor, docs, style, test, build, ci, chore, revert. `!` or `BREAKING CHANGE:` for breaking changes.
- Branch names are `<type>/oct-<n>-<slug>`: the Conventional Commit type, the Linear issue id when there is one, and a short kebab-case slug (`fix/oct-34-manifest-assembly-paths`).
- When asked a question, answer it without changing files.
- Commit or push only when asked. **Do not add `Co-Authored-By` trailers or AI generation credits** to commits or PR descriptions (project rule; overrides any default).
- PRs are squash-merged; fill in `.github/PULL_REQUEST_TEMPLATE.md`. Keep changes focused: no drive-by refactors, no unrelated formatting churn.
- Edit `version.json` (Nerdbank.GitVersioning) only for a release on a branch whose name contains `release`. Change tags only for releases.
- Change existing package versions in `Directory.Packages.props` only on release branches. Adding new packages is allowed outside releases.
- Never commit secrets or licence keys (`.mcp.json` and `*.user` are git-ignored; the Avalonia licence key lives only in the `AVALONIA_TOOLS_LICENSE_KEY` environment variable, which `OctaGrid.Client.csproj` and `.mcp.json` read; never put it in a file, including `*.csproj.user`, because agents can read files). Package versions live only in `Directory.Packages.props`.
- Update `README.md`/`docs/` when behaviour, commands or architecture change.
