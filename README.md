# OctaGrid

[![Get it from Microsoft](https://get.microsoft.com/images/en-us%20dark.svg)](https://apps.microsoft.com/detail/9NWQ15C73TXL?mode=direct)

[![Coverage Status](https://coveralls.io/repos/github/OctaGrid-apps/OctaGrid/badge.svg?branch=main)](https://coveralls.io/github/OctaGrid-apps/OctaGrid?branch=main)

OctaGrid is a modern, cross-platform desktop application for managing and monitoring 3D printers from a single dashboard. Built with [.NET 11](https://dotnet.microsoft.com/) and [Avalonia UI](https://avaloniaui.net/).

**Website:** [octagrid.org](https://octagrid.org)

> [!WARNING]
> **Pre-Alpha Release**: OctaGrid is currently in early pre-alpha. Features and local database schemas may change between releases. Please report any bugs or suggestions in [GitHub Issues](https://github.com/OctaGrid-apps/OctaGrid/issues).

---

## Features

- **Multi-Printer Dashboard**: Monitor multiple printers simultaneously with real-time temperature graphs, progress bars, and print statuses.
- **Places**: Arrange the printers on the dashboard the way they stand on your racks, tables and floor, fill a whole rack with one click per printer, and find one by its name or position.
- **Sorting**: Sort the dashboard's cards by name, by which printers need attention or by time left. Cards never change places while you reach for one.
- **Needs Attention**: See at a glance which printers failed, paused or reported a new error, where they stand and why.
- **Local-First Architecture**: Runs fully locally with an embedded in-process agent and SQLite database—no cloud connection required.
- **Pinned Actions**: Pin a printer's actions (a light, a macro, your own G-code) on its page and put them in order; the first four are buttons on its dashboard card. The chamber light of a Bambu Lab printer is pinned from the start.
- **Motion**: Home a printer and move X, Y and Z from its page while no job is running.
- **Extruder**: Extrude or retract 10 mm of filament from a printer's page once the nozzle is hot, while the printer is ready or paused. Works with Klipper printers that have one extruder and the Bambu Lab printers with the newer report format, such as the H2D and H2S.
- **Temperatures**: Set the nozzle and bed temperatures, or turn the heaters off, from the printer's page.
- **Camera**: See the printer's camera on its page or in a window of its own. It is off until you enable it for a printer. Works with MJPEG webcams on Klipper printers and the cameras of the Bambu Lab A1, P1, X1, X2D, P2S, P3C, H2 and H3C. All of these except the A1 and P1 need Windows, and LAN live view turned on in the printer's settings.
- **File Management & G-code Preview**: Browse, upload, delete, and inspect files on your printers with embedded thumbnail generation.
- **File Library**: Keep G-code and 3MF files on your computer, organized in folders, with search and drag and drop. Send a file to a printer from the library with "Send to printer" (Moonraker takes G-code, Bambu Lab takes 3MF).
- **Receive files from slicers**: Turn it on in Settings and add a printer host of the type "OctoPrint" in PrusaSlicer or OrcaSlicer with the address and API key shown there. Uploaded files wait in the library page until you send them to a printer, add them to the library or discard them; nothing prints without your confirmation. Only slicers on the same computer can upload.
- **Find Printers on the Network**: When adding a printer, **Find printers on the network** lists the Bambu Lab printers on your network and fills in the connector, address, serial number and name of the one you choose; you add the access code. Printers you already added are hidden until you untick **Hide added printers**, and a long list can be filtered by name, model or address.
- **Modern Fluent Design**: Native Windows 11 Mica backdrop support, Dark/Light themes, and responsive navigation.
- **Runs in the Background**: Starts when you sign in to Windows and stays in the notification area when you close the window, so your printers are monitored all the time. While the window is hidden, Windows notifications tell you when a print finishes, fails or pauses, or the printer reports a problem. Both are on by default and can be turned off in **Settings > Background**. The portable copy does not start at sign-in.

---

## Supported Printers & Protocols

| Protocol | Firmware / Ecosystem | Connection Type |
|---|---|---|
| **Bambu Lab MQTT** | Bambu Lab (X1, P1, A1 series) | Local Network (MQTT + FTPS); a printer that gets a new IP address is found again by its serial number |
| **Moonraker** | Klipper | Local Network (WebSocket JSON-RPC + HTTP) |

---

## Getting Started

### 1. Install via Microsoft Store (Recommended)

Get the latest version directly from the Microsoft Store for seamless background updates and zero SmartScreen warnings:

<a href="https://apps.microsoft.com/detail/9NWQ15C73TXL?mode=direct">
  <img src="https://get.microsoft.com/images/en-us%20dark.svg" width="200" alt="Get it from Microsoft Store" />
</a>

### 2. Download from GitHub Releases

Pre-compiled binaries for Windows (`win-x64`) are available on the [Releases](https://github.com/OctaGrid-apps/OctaGrid/releases) page:
- **Installer**: Download and run the `*-Setup.exe` file (includes built-in auto-updates).
- **Portable**: Download `OctaGrid-win-Portable.zip`, extract the archive, and launch `OctaGrid.exe`. The portable copy updates itself like the installed one.

Bambu Lab printers announce their address on the local network (UDP port 2021). OctaGrid listens for these announcements to find a printer again after its IP address changed. The Microsoft Store version allows them through Windows Firewall on private networks when it is installed. With the installer or the portable copy, Windows asks the first time a Bambu Lab printer connects: allow OctaGrid on private networks, or printers that change address are not found again.

OctaGrid remembers a Bambu Lab printer's certificate the first time it connects and sends the access code only to that certificate afterwards. If it changes, the printer stays disconnected until you open its settings and choose **Trust new certificate**. If only the printer's file server shows another certificate, the printer stays connected and just its files are unavailable until you trust it there.

> [!NOTE]
> Releases marked **Pre-release** (for example `1.0.17-pre-alpha`) are early builds for testers. The Microsoft Store only receives stable releases. See [Versioning & Releases](docs/VERSIONING.md).

All local data, configuration, and printer profiles are safely stored in `%AppData%\OctaGrid` (`%AppData%\OctaGrid\octagrid.db`). Printer passwords, access codes and API keys are encrypted in that file. The encryption key is kept in the Windows Credential Manager, so a copy of the file alone does not reveal them, and they have to be entered again on another machine. To move printers to another install, use **Export** and **Import** on the Printers page: the file leaves secrets out unless you choose to include them. With Expert mode on, you can also include the custom actions you wrote for the printers.

### Uninstalling

Uninstalling the installed version removes the app, its start at sign-in, and the cache of file details and thumbnails read from printers (`%LocalAppData%\OctaGrid.Data\file-cache\local`). Updates keep the cache. Your printers, places, settings, library files (`%LocalAppData%\OctaGrid.Data\library`) and waiting slicer files (`%LocalAppData%\OctaGrid.Data\slicer-inbox`) stay, so a reinstall picks them up again. Uninstalling the Microsoft Store version lets Windows remove the data that version stored.

To remove OctaGrid completely, after uninstalling delete:
- `%AppData%\OctaGrid` (database, settings, logs, extensions)
- `%LocalAppData%\OctaGrid.Data` (connector data, file caches, library files, waiting slicer files and temporary files)
- In **Credential Manager > Windows Credentials**, the entries `OctaGrid/secrets-key` (the key that encrypts printer credentials) and `OctaGrid`

The portable version has no uninstaller: delete its folder, then the items above.

---

## Building from Source

### Prerequisites

- [.NET 11.0 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) or later
- Visual Studio 2026, JetBrains Rider, or VS Code with C# Dev Kit

### Clone & Build

```powershell
git clone https://github.com/OctaGrid-apps/OctaGrid.git
cd OctaGrid
dotnet build OctaGrid.slnx
```

### Run Desktop Client

```powershell
dotnet run --project src/OctaGrid.Client/OctaGrid.Client.Desktop/OctaGrid.Client.Desktop.csproj
```

---

## Documentation

| Document | Contents |
|---|---|
| [Versioning & Releases](docs/VERSIONING.md) | Version scheme, release channels, release process, auto-updates |
| [Spacing guidelines](docs/SPACING.md) | Spacing tokens and layout style classes |
| [Typography guidelines](docs/TYPOGRAPHY.md) | Type scale, text roles and style classes |

---

## Development Setup

### Avalonia Accelerate License Key

The client project references `AvaloniaUI.DiagnosticsSupport`, which needs an Avalonia license key. The key is read from the `AVALONIA_TOOLS_LICENSE_KEY` environment variable (see `OctaGrid.Client.csproj`). Set it once for your user account, then restart your IDE, terminal and agent so they pick it up:

```powershell
[Environment]::SetEnvironmentVariable("AVALONIA_TOOLS_LICENSE_KEY", "avln_on_key:v1:YOUR_LICENSE_KEY_HERE", "User")
```


---

## Commit Conventions

OctaGrid follows the [Conventional Commits](https://www.conventionalcommits.org/) specification for all git commits. This enables automated release notes and changelog generation.

### Format

```text
<type>(<optional scope>): <description>

[optional body]

[optional footer(s)]
```

### Commit Types

| Type | Description | Example |
|---|---|---|
| `feat` | A new user-facing feature or capability | `feat(dashboard): add real-time temperature graph` |
| `fix` | A bug fix | `fix(agent): reconnect WebSocket on disconnect` |
| `refactor` | Code restructuring without changing behavior or adding features | `refactor(client): simplify message handler` |
| `perf` | Performance improvement or optimization | `perf(ui): optimize printer card redraws` |
| `style` | Formatting, spacing, or visual theme polish | `style(theme): update Mica theme border radius` |
| `build` | Changes to build scripts, dependencies, or packaging | `build(msix): configure makepri automatic indexing` |
| `ci` | Changes to CI/CD workflows and automation scripts | `ci(github): add build and test workflow` |
| `docs` | Documentation updates (README, docs) | `docs: document commit conventions and git hooks` |
| `test` | Adding or correcting unit/integration tests | `test(sync): add tests for local agent synchronizer` |
| `chore` | Miscellaneous maintenance tasks | `chore: update .gitignore and cleanup unused files` |
| `revert` | Reverts a previous commit | `revert: feat(dashboard): add real-time temperature graph` |

Pull request titles follow the same format: pull requests are squash-merged, the PR title becomes the commit subject, and CI validates it.

### Breaking Changes

Append an exclamation mark (`!`) after the type/scope or include `BREAKING CHANGE:` in the commit footer:
```text
feat(api)!: migrate printer pairing protocol to v2
```

### Local Git Hook Setup

The repository includes a pre-configured hook in `.githooks/commit-msg` that validates commit messages locally before commits are created.

To enable it, run once in your cloned repository:

```powershell
git config core.hooksPath .githooks
```

---

## Versioning & Release Process

OctaGrid follows [Semantic Versioning 2.0](https://semver.org) with pre-release channels
(`1.0.17-pre-alpha`, `1.1.0-preview.1`, `1.1.0`). [`version.json`](version.json) is the single
source of truth; release tags must be `v` + that version. See
**[docs/VERSIONING.md](docs/VERSIONING.md)** for channels, the release process and auto-update behaviour.

---

## License

This project is licensed under the [MIT License](LICENSE.txt).
