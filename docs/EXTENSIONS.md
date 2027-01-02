# Extensions

Two words are used throughout OctaGrid, and they mean different things:

- An **extension** is what gets installed: a package with a manifest that the user installs, trusts, turns on or off
  and removes.
- A **connector** is what an extension provides today: the code that talks to one family of printers. A printer is
  assigned a connector. `connector` is the only extension kind for now.

OctaGrid loads extensions from two places: the built-in ones that ship with the app, and the ones users put in the
extensions folder. Both appear under **Settings > Extensions**.

## Extensions folder

Extensions are loaded from `extensions` inside the OctaGrid data folder
(`%AppData%\OctaGrid\extensions` on Windows). Two layouts are supported:

```text
extensions/
  acme.prusalink/            installed package: <id>/<version>/
    1.0.0/
      octagrid-extension.json
      Acme.PrusaLink.dll
    1.1.0/                   only the highest version is loaded
      ...
  my-connector/              developer folder: a build output folder with the manifest next to the DLL
    octagrid-extension.json
    MyConnector.dll
```

Extensions are found when OctaGrid starts. Use **Settings > Extensions** to install and remove them (see below); if you copy files into the folder yourself, restart OctaGrid.

## Manifest

Every extension has an `octagrid-extension.json` at its root:

```json
{
  "id": "acme.prusalink",
  "name": "PrusaLink",
  "version": "1.0.0",
  "publisher": "Acme",
  "kind": "connector",
  "host": ">=1.0.19-pre-alpha <2.0.0",
  "assembly": "Acme.PrusaLink.dll",
  "entryType": "Acme.PrusaLink.PrusaLinkConnector"
}
```

| Field | Meaning |
|---|---|
| `id` | `publisher.name`, lowercase letters, digits and hyphens. Must equal the connector's `Descriptor.Id`. |
| `version` | SemVer version of the extension. |
| `host` | Versions of OctaGrid the extension works with: comparators separated by spaces (`>=`, `>`, `<=`, `<`, `=`). |
| `assembly` | The extension DLL, relative to the manifest. It cannot point outside the folder. |
| `entryType` | Full name of the class that implements `IConnector`. |
| `permissions` | Optional list such as `["network", "files"]`. Shown when the user is asked to trust the extension. It is a declaration, not a sandbox. |
| `projectUrl` | Optional web page of the extension (repository or home page), an absolute `http` or `https` address (anything else is ignored and logged as a warning). Shown as a link in the extension list. |

The class needs a public parameterless constructor, or one that takes an `ILoggerFactory`.

### Host version ranges

A range is a list of comparators that must all hold: `>=1.1.0 <2.0.0` means "1.1.0 or later, before 2.0.0".

**Pre-releases.** A pre-release OctaGrid (for example `1.0.20-pre-alpha.1`) is only accepted by a range that names a
pre-release somewhere, such as `>=1.0.19-pre-alpha <2.0.0`. That tells OctaGrid the extension may run on pre-releases, and
the comparators then decide as usual: this range accepts `1.0.19-pre-alpha.7` and `1.0.20-pre-alpha.1`, and still refuses
`2.0.0-pre-alpha.1` (the next major version has started) and `1.0.18-pre-alpha.2`. A range such as `>=1.0.0 <2.0.0` accepts
stable versions of OctaGrid only, so while OctaGrid is in pre-alpha write the lower bound with the pre-release label.
When an extension is refused for this reason, the message says what to write.

## States

| State | Meaning |
|---|---|
| Loaded | Available to printers. |
| Needs approval | Installed, but not run yet. Its code is not loaded until the user trusts it. |
| Disabled | Turned off by the user, or removed and waiting for a restart. |
| Incompatible | The `host` range does not include this version of OctaGrid. The reason names both versions. |
| Failed | The manifest, the assembly or the connector could not be loaded, or the id is already used. The reason says why. |

One extension that is incompatible or fails never stops OctaGrid or the other extensions from loading.

## Isolation

Each extension is loaded into its own `AssemblyLoadContext`. The connector SDK (`OctaGrid.Extensions.Abstractions`),
its model types (`OctaGrid.Extensions.Models`), `Microsoft.Extensions.*` and the .NET libraries come from OctaGrid, so `IConnector` is the same
type on both sides. Any other library the extension uses (for example an MQTT client) is loaded from the extension's
own folder, so it cannot clash with the versions OctaGrid or other extensions use.

Extensions run in the OctaGrid process with the same permissions as OctaGrid. Only install extensions you trust.

## Installing, trusting and removing

**Install** from **Settings > Extensions**: *Install from file…* takes a `.octaext` (a zip) or `.zip` file, *Install from
folder…* takes a folder. Both need `octagrid-extension.json` at the top level (a zip may keep everything inside one
top-level folder). The package is copied to `extensions/<id>/<version>/`. Packages are limited to 5000 files and 256 MB
unpacked, and a package with a path that leaves its folder is rejected. Installing never runs any extension code.

Extensions are installed **per agent**: each agent runs its own set. With more than one agent, the dialog asks which
agent to manage. The client reads the package (a folder is zipped first) and sends it to that agent, so the agent may
be on another computer.

**Trust.** An installed extension starts as *Needs approval*. **Review…** shows the publisher and the declared
permissions and asks whether to trust it. Only then is its code loaded, and it works immediately, with no restart.
The approval is saved for that exact version, upper and lower case included: installing another version asks again.
Extensions that are already approved load at start. Built-in extensions need no approval.

**Remove** deletes every installed version of an extension and forgets the approval. An extension that is running has its files locked on
Windows, so it is turned off at once and its folder is marked and deleted the next time OctaGrid starts. Built-in
extensions cannot be removed, only turned off. To install a newer version of a running extension, install it and
restart OctaGrid.

## Developer mode

**Developer mode** (Settings > Advanced, off by default, asks before it turns on) offers the tools for extension authors
and troubleshooting: the developer folder described here, and **Debug logging**.

The developer folder loads an extension straight from the folder you build it into, so you do not install it, restart
OctaGrid or approve it after every change.

**Turn on Developer mode first**, then name the folder in one of three ways (the first that is set wins):

1. `OctaGrid --extensions-dev <folder>` (or `--extensions-dev=<folder>`), for a launch profile.
2. The environment variable `OCTAGRID_EXTENSIONS_DEV=<folder>`.
3. **Settings > Extensions > Developer folder > Choose folder…**, which is remembered for the next start.

With Developer mode off, options 1 and 2 load nothing and the log says why. Turning Developer mode off unloads the
developer extensions, says how many there were, forgets the chosen folder and turns Debug logging off.

The agent decides whether it loads developer extensions (`IDeveloperModePolicy`, provided by its host, refusing when
there is none), so a client cannot make it load code on its own. In Local mode the app and its agent are one process,
and the app's Developer mode setting is the agent's.

The folder is on the agent's computer, so it belongs to one agent: the one chosen in the dialog, which is
remembered with the folder. Options 1 and 2 use that remembered agent, or the only agent when there is one (always the
case in Local mode); with several agents and none remembered, nothing is loaded and the log says so.

The folder is either one extension (it contains `octagrid-extension.json`) or a folder with several extension folders in
it. To get the manifest into your build output, add this to the extension project:

```xml
<ItemGroup>
  <None Include="octagrid-extension.json" CopyToOutputDirectory="PreserveNewest" />
  <!-- The host provides the SDK and its model types; do not ship your own copies. -->
  <ProjectReference Include="..\OctaGrid.Extensions.Abstractions\OctaGrid.Extensions.Abstractions.csproj" Private="false" />
</ItemGroup>
```

What the developer folder does:

- **No approval.** You pointed OctaGrid at your own folder, so the extension is trusted. It is listed as *Developer folder*.
- **Reloads on every build.** OctaGrid watches the folder (`.dll` and `.json` files) and, 0.75 seconds after the last
  write, stops the printers that use the extension, unloads the old version, loads the new one and starts the printers
  again. **Reload** in the dialog does the same on demand.
- **Runs from a copy.** The files are copied to `%LocalAppData%\OctaGrid.Data\temp\extensions-dev` first, so your next build
  can overwrite the originals while the old version is still loaded. Leftover copies are cleaned up the next time a
  developer folder is set. OctaGrid keeps that folder private to your account, and neither loads nor deletes anything
  through it when it is a link: the extension is then listed as *Failed*.
- **Shows build errors.** A manifest that is broken or an extension that cannot be created is listed as *Failed* with the
  reason, and the next good build fixes it.
- **Debugging works.** The extension runs in the OctaGrid process: start OctaGrid with `--extensions-dev <folder>` from
  your IDE, or attach to it, and set breakpoints as usual.

A developer extension cannot have the same id as a built-in or installed extension; remove or rename the other one. It
cannot be removed with **Remove**: choose **Stop using folder** under *Developer folder* instead.

To try it with the sample, turn on Developer mode, run OctaGrid with `--extensions-dev samples/OctaGrid.Extensions.Sample/bin/Debug/net11.0/package/octagrid-samples.demo-printer`,
change `DemoPrinterConnector.cs` (for example the display name) and run `dotnet build samples/OctaGrid.Extensions.Sample`:
the list in Settings > Extensions shows the new name a moment later.

## Reporting state and problems

A connector reports a printer by calling `ITelemetrySink.Send` with a `PrinterTelemetry` snapshot: temperatures, the
state and the print progress. Send a new snapshot when something changes; do not change one after sending it.

**Temperatures are a list of sensors.** `PrinterTelemetry.Temperatures` holds a `TemperatureSensor` for every heater and
sensor the printer reports: an `Id`, a `Role` (`Nozzle`, `Bed`, `Chamber`, `Board`, `Host`, `Driver` or `Other`), the
`Current` value and, for a heater, its `Target`. Like conditions, every snapshot carries the complete set: a sensor that is
left out is gone, and a sensor whose value is not known yet is listed with `Current = null`.

- The id is a contract. OctaGrid keeps the history, and the user's choice of what a chart shows, under it, so it must stay
  the same across reconnects and restarts. Use `TemperatureSensorIds.Nozzle` and `TemperatureSensorIds.Bed` for the
  nozzle and bed of a printer with one tool, and the printer's own name for anything else (for Klipper, the object name,
  such as `temperature_sensor mcu_temp`).
- A printer with several heads (IDEX, toolchanger, dual extruder) lists them in `PrinterTelemetry.Tools`, one
  `PrinterTool` each, marks every head that is printing `IsActive` (both, in IDEX copy or mirror mode), and points each
  nozzle heater at its head with `ToolId`. Leave `Tools` empty for a printer with one nozzle, including one that feeds
  several spools through it.
- Build new lists for each snapshot: a list you change after sending it would change a snapshot already sent.
- OctaGrid keeps at most 16 tools and 64 sensors, drops entries without an id, with an id over 64 characters, or with an
  id (or tool index) that came earlier, turns values that are not finite numbers into `null`, and clears a `ToolId` that
  names no tool.

**Loaded spools are what the start dialog offers.** `PrinterTelemetry.Spools` lists each loaded `PrinterSpool`, with
an empty `Type` when a spool is there but its type is not set. Leave it `null` while the spools are unknown; an empty list means that none is loaded. Every
snapshot carries the complete list. `ToolIds` names the tools a spool can feed: `null` for any tool, empty for none.

- To let users choose, a session that implements `IPrintStartOptions` gives each `PlateFilament` of its plan a `Number`,
  the `SpoolId` it would print from and, on a printer with several tools, its `ToolId`. OctaGrid lists every loaded spool for
  each filament. It lets the user choose those that can feed the tool, and an external one only for the single filament of its
  tool; the others say why they cannot be used. A spool of another type, or without one, can be chosen too, and the dialog
  warns about it: slicers and printers name the same material differently. Never match such a spool without being asked.
- Report the matched spool's colour as `SpoolColor`, and leave a colour that differs out of `Warning`: the dialog shows both.
- A plate whose only `Problem` is a missing spool sets `NeedsSpools`. The user can then load one while the dialog is open,
  choose it and start. Without it the `Problem` blocks the plate until the file is read again.
- `PrintStartChoices.Spools` is `null` when the user changed nothing. Otherwise the connector must print from exactly those
  spools. Check each again just before the start, because it can have been changed since: when its type or colour differs
  from the choice, or it cannot feed the filament, throw a `ValidationException` and send nothing.
- OctaGrid keeps at most 64 spools, and drops those whose `Type` is `null` and those with an id that is missing, repeated or over 64
  characters.

**Filament units are what the printer page shows.** `PrinterTelemetry.FilamentUnits` lists each `FilamentUnit` (a unit
such as an AMS or MMU, or an external holder) with every `FilamentSlot` it has, the empty ones too. It is separate from
`Spools`: a slot that is empty, or that a print cannot use, still appears here. Every snapshot carries the complete list;
leave it empty while the layout is unknown, and the page shows no card. `Type` is `null` when the slot is empty or its type
is not set, and `Color` is six hex digits or `null`. Set `IsLoaded` on every slot whose filament is in a nozzle, and
`FilamentUnit.Humidity` to the percentage when the unit measures it. OctaGrid keeps at most 32 units of 16 slots.

**Problems are conditions, not messages.** `PrinterTelemetry.Conditions` lists everything that is wrong with the printer
*right now*, each as a `PrinterCondition` with a stable `Code` (such as `connection.failed`), a `Severity` and a short
`Message`. Every snapshot carries the complete set, so a problem that is over is simply left out; there is nothing to
clear. Keep the same `Code` while the same problem lasts, and keep the list to a handful of entries. OctaGrid keeps at
most 10 per snapshot (the most serious), cuts long text, and ignores entries without a code or message. It sets `Since`
(when the condition appeared or last changed) itself, so leave that out.

**You do not write a history.** OctaGrid compares each snapshot with the previous one and records an event when the state
changes and when a condition appears, changes or goes away. A client that connects later, or is closed and reopened,
asks for those events (the printer card's *Show events* button). The history is kept in memory, per printer, in a fixed
size (the oldest events are dropped first), and it starts over when OctaGrid restarts. Repeats of the previous event are
not recorded again, and a burst of information events is rate-limited; warnings and errors are never dropped by that limit.

While the state is `Offline`, a condition that is missing from a snapshot counts as *unknown*, not *resolved*: a connector
that cannot reach the printer cannot know that a problem went away. The "resolved" event is recorded once the printer
reports again without it.

**A printer at a new address.** A connector that reaches a printer somewhere else than its saved address, and has proved
it is the same printer, can report a condition with `SuggestedAddress` set (at most 128 characters; a longer one is
dropped) for as long as it is connected there. The app marks the printer on the Printers page and offers to save exactly
that value to the connector's first non-secret `Url` setting.

## Receiving files from the library

Files in the user's library can be sent to a printer ("Send to printer" on the Library page). A connector that can store
a file on its printer lists the file name endings it takes in `ConnectorDescriptor.UploadExtensions` (for example
`[".gcode"]`, or `[".gcode.3mf", ".3mf"]`). A file is offered to a printer only when its name ends with one of them,
compared without regard to case; with the default, an empty list, no file is offered. Sending stores the file through
`IPrinterSession` as the Files capability does for any upload, and never
starts a print.

Before any upload OctaGrid calls `IFileStorage.FindFileAsync` and asks the user when the printer already has the file,
so `UploadFileAsync` may replace a file of the same name. The default lists all files and compares names exactly. Override
it when your printer can look up one file, stores an upload under another name, or treats names that differ only in case
as the same file. Return the file under its name on the printer, which the question shows, and null only when no file
would be replaced. Throw when the printer could not be read, so that nothing is overwritten unasked.

## Sending files to the user

A connector that can copy a file from its printer implements `IFileDownload` and declares
`ConnectorCapabilities.FileDownload`, together with `Files` so the user can see which files there are. The file list of
its printers then offers **Download** in each file's menu. `DownloadFileAsync` gets the name as `ListFilesAsync` gave it
and a stream to write the whole file to, unchanged; do not dispose it. OctaGrid keeps what you write in a temporary file
on the agent until the user has it, refuses a file larger than 1 GB, and deletes the temporary file when the download
ends, is cancelled or is left unread. Throw `NotFoundException` for a file that is not on the printer and
`StorageUnavailableException` when the printer could not be read. Downloading needs the same permission as uploading and
deleting files.

## Moving the printer

A connector that can home its printers and move their axes implements `IMotionControl` and declares
`ConnectorCapabilities.Motion`. The printer's page then shows a Motion card to users who may control prints. OctaGrid
calls it only while the printer is ready (`MotionRules.CanMoveIn`) and only with a move `MotionRules.IsAllowed` accepts:
0.1, 1, 10 or 50 mm, at most 10 mm on Z.

A printer can change filament without a job, while its state still says it is ready. Report
`PrinterTelemetry.IsChangingFilament` for as long as it does, and OctaGrid does not move or home it. The Bambu Lab
connector reports it, the Moonraker connector does not.

`MoveAsync` is relative. Send it as one command that leaves the printer's positioning mode as it was. The Moonraker
connector saves and restores Klipper's G-code state, restores it again when the move fails or is given up, and tells
the user when it cannot. The Bambu Lab
connector sends the G-code of Bambu Studio's axis buttons, with the firmware's end stops on, and refuses to move an
axis the printer does not report as homed.

The agent takes one motion command at a time per printer. A Bambu Lab printer answers when it has the command, not when
the move ends, so more moves can be sent while it is still moving. When nobody knows whether the printer took a command,
throw `UnconfirmedCommandException` and do not send it again.

## Setting temperatures

A connector that can set the target of a heater implements `ITemperatureControl` and declares
`ConnectorCapabilities.TemperatureControl`. Report `TemperatureSensor.MaxTarget`, the highest target in whole °C, for every
heater the user may set. Without it the heater's target cannot be set, so leave it `null` while the limit is not known
rather than guess. On the printer's page the tiles of these nozzles and the bed then open an editor for users who may
control prints.

OctaGrid calls `SetTemperatureAsync` with the id of a heater in your last snapshot and a target from 0 (off) to its
`MaxTarget`, never over 500. `TemperatureRules.CanSetIn` decides when: while the printer is ready, paused or printing, but a
heater is not turned off while printing. It is not called while `PrinterTelemetry.IsChangingFilament` is set.

Return once the printer accepted the target, without waiting for the heater. When nobody knows whether the printer took
it, throw `UnconfirmedCommandException` and do not send it again. The Bambu Lab connector takes the limits from the
printer's model, the Moonraker connector from `max_temp` in Klipper's configuration.

## Extruding and retracting

A connector that can move filament by hand implements `IExtrusionControl` and declares `ConnectorCapabilities.Extrusion`.
Report `TemperatureSensor.MinExtrudeTemperature`, the lowest temperature in whole °C at which the printer moves filament,
for every nozzle that can do it. Leave it `null` for a printer that cannot. The printer's page then shows **Extrude** and
**Retract** to users who may control prints.

OctaGrid calls `ExtrudeAsync` with 10 mm or -10 mm (`ExtrusionRules.IsAllowed`) and the id of the active nozzle
(`ExtrusionRules.ActiveNozzle`): the nozzle of the one active tool, or the only nozzle of a printer without tools. It does so
only while the printer is ready or paused, not while `PrinterTelemetry.IsChangingFilament` is set, and only when the nozzle
is at its lowest temperature and at most 10 °C below its target. Report `null` while the printer switches nozzles.

The agent takes one extrusion or motion command at a time per printer, until the connector returns. As with moves, a Bambu
Lab printer answers before the filament or axis has stopped.

Send it as one command that leaves the printer's extrusion mode as it was. When nobody knows whether the printer took it,
throw `UnconfirmedCommandException` and do not send it again. The Moonraker connector takes the lowest temperature from
`min_extrude_temp` in Klipper's configuration. It leaves printers with several extruders out, as a tool change still in
Klipper's queue could send the filament through another nozzle. The Bambu Lab connector uses 170 °C, as Bambu Studio does,
and offers it only on printers whose report has `cfg`, `fun`, `aux` and `stat`; older ones need G-code that was never
recorded.

## Editing loaded filament

A connector that can set the type and colour of a loaded filament implements `IFilamentEditor` and declares
`ConnectorCapabilities.FilamentEditing`. List the types the user can choose from in `ConnectorDescriptor.FilamentTypes`, and
set `FilamentSlot.Id` on every slot that can be changed (the same id as its `PrinterSpool`). Leave it `null` on the others,
such as an empty slot or a spool the printer identified itself. The printer's page then opens a form from each slot with an id,
for users who may control prints. Report `Type` without surrounding spaces and with at most 64 characters, and `Color` as six
hex digits or `null`: a slot with any other value cannot be edited.

OctaGrid calls `EditFilamentAsync` only while the printer is ready (`MotionRules.CanMoveIn`), not while
`PrinterTelemetry.IsChangingFilament` is set, only when the slot in the last snapshot still holds what the user saw, and one
edit at a time per printer.
Check `FilamentEdit.IsFor` again against the newest report and throw `ConflictException` when it does not match. A `null` type
keeps the slot's type and everything else the printer knows about that filament, so a type that is not in the list can still get
another colour. Return once the printer has accepted the change, and throw `UnconfirmedCommandException` when only part of it is
certain.

## Showing a camera

A connector whose printers can have a camera implements `ICameraSource` and declares `ConnectorCapabilities.Camera`. The
printer's page then asks `GetCameraAsync` and shows a camera card, unless the answer is `null` (this printer has no camera
you can show). The camera is off until the user turns it on, so do not connect to it there. The answer also says how the
pictures are turned: `Rotation` first (clockwise), then `FlipHorizontal` and `FlipVertical`.

`StreamCameraAsync` connects to the camera and yields one JPEG after another until its token is cancelled. OctaGrid runs
one stream per printer, however many windows show it, and ends it a few seconds after the last one stopped watching. It
keeps only the newest picture, so do not buffer them. It drops pictures that `CameraFrameRules.IsAcceptable` refuses (no
JPEG, over 4 MB, or over 4096 pixels on a side) and gives up after ten in a row. Bound what you read by the same limits,
and do not reconnect: the stream is started again while somebody watches. The one exception is a camera that ends every
session as a matter of course, as the X1 Carbon does after about a minute: go on in a new session without an error, but
only after one that showed a picture. When no picture arrives for about 15 seconds,
or the camera cannot be reached, throw `CameraUnavailableException` with a message for the user.

A camera's address can come from the printer and lead to another host. Send none of the printer's secrets there, do not
follow redirects, and do not log the address: it can hold a password.

The Moonraker connector shows the first enabled webcam of the printer's list: an MJPEG stream, or snapshots once a second
when the webcam streams in another way, such as WebRTC. The Bambu Lab connector reads the pictures of the A1 and P1. The
X1, X2D, P2S, P3C, H2 and H3C send H.264 video instead (RTSP over TLS, with LAN live view on). It decodes that itself with
the decoder of Windows and yields up to ten pictures a second, so these models show no camera on another system until
there is another `IVideoDecoder`.

## Reporting the console

Raw console output (for example G-code responses such as `ok` or a temperature report) is not state and does not belong in
a snapshot. A connector that can read it implements `IConsoleOutput` and declares `ConnectorCapabilities.Console`. Before
the session runs, OctaGrid calls `SetConsoleSink` with an `IConsoleSink`; write each line the printer reports to its
`WriteLine`, from any thread. Printers of that connector then get a **Console** tab on their page, and printers of other
connectors do not.

You can pass on whatever the printer sends. OctaGrid splits text into lines, skips empty ones, replaces control
characters, cuts very long lines and rate limits a printer that floods the console (it then records how many lines were
skipped). It keeps the last 500 lines per printer in memory, and they are gone when OctaGrid restarts.

`IConsoleOutput` is read-only: it does not let anyone send a command to the printer.

### Taking commands

A connector that can also run what the user types (a line of G-code, a Klipper macro) implements `IConsoleInput` and
declares `ConnectorCapabilities.ConsoleCommands`, together with `Console` so the user sees the answer. The host calls
`SendCommandAsync` with one command; return when the printer accepted it, and write what the printer answers to the
console sink. When the printer rejects the command or cannot be reached, throw an exception whose message tells the
user what went wrong (an `AppException` from `OctaGrid.Extensions.Models.Exceptions`, such as `ValidationException` for a rejected command).

Sending a command can change or stop what the printer is doing, so OctaGrid is careful with it:

- The command box appears only when the user turned on **Expert mode** in Settings (it asks first), and only for
  connectors that declare `ConsoleCommands`.
- A command is one line of plain text of at most 256 characters (`ConsoleCommandRules`). OctaGrid checks this where the
  user types it and again before it reaches your connector, so you never get several lines, control characters or
  Unicode line separators.
- Expert mode is the user's confirmation that they know what they send, so commands are not confirmed one by one.
- Commands can overlap. The box is emptied as soon as a command is on its way and OctaGrid does not wait for it to
  finish before passing on the next, so an emergency stop (`M112`) can reach a printer that is still busy with a long
  command. Your connector has to cope with a call while an earlier one is still running.
- The command is shown in the console as `> command` before it is sent. Only its name (`M587`, or a macro name) is written to the
  application log, because the arguments can hold a secret such as a Wi-Fi password.

### Secrets and encryption

OctaGrid stores a setting with `Secret` encrypted, but your connector decides how it travels to the printer. When it is
encrypted only for some addresses, list their URL schemes in `EncryptedSchemes` of the address field, for example
`EncryptedSchemes = ["https", "wss"]`. The printer form then warns, without refusing, when a secret is entered or saved and
the address has another scheme or none. Leave it out when your connector always encrypts. A connector that never
encrypts should say so in the `Help` of the secret.

### Trusting a printer's identity

A printer on the local network usually has a certificate that no public authority vouches for. A connector can remember
what the printer identified itself with on the first connection, in `IConnectorContext.DataDirectory`, and refuse to send
the secret when that changes. To let the user accept the change, report a condition with `IdentityToTrust` set (such as
the certificate's fingerprint, at most 128 characters; a longer one is dropped) and implement `IPrinterIdentityTrust` on
the session. The printer's settings then show the condition with a **Trust new certificate** button, for users who may
manage printers. `TrustIdentityAsync` gets the value the user was shown: refuse any other, store the decision, then
connect again. Never trust an identity because the stored one cannot be read. If two decisions can wait at once, give each
its own value, so an approval never counts for the other one. Finish or refuse an approval before `RunAsync` returns: the
printer's next session may already read what is stored.

`TestConnectionAsync` must check the remembered identity too, before it sends the secret: for a saved printer it gets
that printer's `DataDirectory`. It must not remember a new identity. A printer that is not saved yet gets a folder that
all such tests share.

The Bambu Lab connector remembers the SHA-256 of the certificate's public key after the first accepted login, so a
renewed certificate with the same key is not a change. It checks the key before every login, over MQTT and FTPS.

- **Test connection** checks the key as well, but never remembers one. When a serial number is entered, the certificate
  must also name it.
- The first connection is trusted: a device that poses as the printer then is not noticed. A printer moved to another
  agent, or imported from a file, starts over with a first connection.
- FTPS must show the key MQTT is known by. A printer that uses another one for its files asks once more.
- Changing the address or serial number keeps the remembered key, so pointing a printer at another one asks. Exports
  leave the key out. Deleting a printer leaves its small file behind.

### Printer actions

A connector that can do things on request, such as switching the printer's light or running a Klipper macro,
implements `IPrinterActions` and declares `ConnectorCapabilities.Actions`. Each printer has its own list, so the actions
are asked of the session, not declared in the `ConnectorDescriptor`: `GetActionsAsync` returns them as
`PrinterActionDescriptor`s, each with an id, a name, an icon key, an optional colour (six hex digits, `RRGGBB`), its kind
(a button, or a toggle with its current state in `IsOn`), its parameters, its danger and the printer states it may run in.

The client sends the action id, values and the agent's confirmation revision. The agent computes it after applying
valid overrides. Keep `Revision` for connector code identity. The agent includes non-secret `SettingFieldType.Url`
fields and the non-secret `url`, `host` and `serialNumber` keys. Declare addresses as URL fields.
For any additional target settings implement `IPrinterActionTarget`. Include stable identifiers such as a learned serial, exclude
credentials and telemetry, and guard submission against replacement. Return null while the target is unknown.
The connector must start the checked submission before returning its task and keep the same target until it completes.

Before `RunActionAsync` is called, the agent checks the
run against the list `GetActionsAsync` returns at that moment, with what users changed about the action applied (see
below):

- the listed action still matches the confirmed revision (otherwise `ActionChangedException`);
- the user may run an action that dangerous: `High` needs the permission to send commands, the others the permission
  to control prints (otherwise `ForbiddenException`);
- the values pass `PrinterActionRules`: only declared parameters, required ones present, one line of at most 256
  characters, booleans and choices from what is declared, and numbers within the parameter's `Minimum` and `Maximum`. A
  number parameter without both limits refuses every value;
- a toggle says the state to switch to (`PrinterActionRun.On`), so running it twice does no harm, and a button does not;
- the printer's last reported state is one of the action's `AvailableStates` (otherwise `ActionUnavailableException`).

Each separately submitted console line must still match the confirmed definition and allowed states.
For built-in actions with several physical commands, implement `IMultiCommandPrinterActions`.
Prepare an ordered sequence bound to the same connection. The agent checks the action again before
each submission, including between the two chamber lights on a Bambu H2.
An interrupted sequence can leave the printer partly through an action. Never replay it automatically.
A value you pass on to the printer (into a macro call, for
example) still has to be written so that it cannot add anything to the command. Declare actions you know little about,
such as discovered macros, as `PrinterActionSource.Discovered`. When you cannot tell in which states one is safe to run,
leave its `AvailableStates` empty: it then never runs until a user chooses its states (Customize). The card marks such an
action with a dot and counts them under its group's heading ("28 macros need setup before they can run"). **Hide all** next to
that count hides them for everyone; only a user who may manage the printer sees it.

Users' changes are kept by action id, so two things protect them from an action that only shares an id with the one
they set up:

- **`Revision`:** give an action whose code can change under the same id (a macro) a short fingerprint of that code.
  A change records the revision it was made for; once the printer offers the action with another one, the change's
  danger and states no longer apply (its name, icon and colour still do), and the action needs setup again.
  A change saved while the action had no revision counts as made for other code once the action has one.
- **`IPrinterActions.ActionsChanged`:** raise it once your list is complete, whenever it changes, and whenever a toggle's `IsOn`
  changes, also when something other than OctaGrid switched it. Open pages and dashboard cards then read the list again,
  so do not raise it for every report of the printer, nor from inside `GetActionsAsync`. The agent also tells the backend the action ids, only when they
  differ from the last ones it sent (and again on the first push of the printers' settings after the agent starts). What users changed about an action the printer leaves out (customized,
  hidden, pinned or ordered) is forgotten after 30 days on which a complete online inventory confirmed its absence.
  Failed discovery pauses the count even for actions previously reported missing.
  A user can clear these settings sooner, in edit mode.

Discovered actions need a nonempty code revision and `IVerifiedPrinterActions`. Guard the original descriptor
through the final handoff. Moonraker drops macro metadata on a new connection, Klipper disconnect, shutdown or
restart. Failed or timed-out discovery leaves macros unavailable and other printer functions independent.
Keep `IPrinterActions.IsActionListComplete` false until a successful discovery so missing actions do not count
toward expiry. This also applies to built-in actions. Bambu waits for a fresh `lights_report` on each connection.
Only a successful current discovery can supply executable macros. The top-level fingerprint cannot cover helper
macros, firmware changes outside observed notifications or atomic execution on the printer. Exclude these macros
from unattended use.

The Moonraker connector offers each Klipper macro this way, with no states, a revision hashed from its template (each
line trimmed, empty lines left out, so reformatting alone does not change it), and `ActionsChanged` raised after each
read of the macros. The parameters its template reads (`params.TEMP`,
`params['TEMP']`, `'TEMP' in params`) become optional text fields, filled in with a written-out `default(...)`. A field
left empty is not sent, so the macro's own default applies; a value is sent as `KEY=value` and may hold no space,
quote, `;` or `#`, so it cannot add a parameter, a command or a comment. What a value means is Klipper's to check: it
refuses a temperature above a heater's `max_temp`, and an aborted macro may already have moved the printer.

The Bambu Lab connector offers a **Chamber light** toggle, which runs in any state. It switches every chamber light the
printer lists in its `lights_report` (`chamber_light`, and `chamber_light2` on the H2 models), as Bambu Studio does, and
shows the first one's state. It is pinned by default. Each light must acknowledge the command before the next
one is sent. A missing reply after submission stops the sequence and leaves the outcome uncertain.

The printer's page lists the actions the user may run on its Overview tab, grouped by where they come from: the
connector's own (**Printer**), found on the printer (**Macros**, `Discovered`) and written by users (**Custom**). An
action outside its states stays there, disabled, and says when it can run. A user who may manage the printer arranges
the actions in edit mode (the card's edit button): every action is listed, hidden ones too, none runs, and an action is
dragged to another place in its group. Hiding an action for everyone and showing it again are in its right-click menu,
and so is pinning it: pinned actions are listed first, under **Pinned**, and the first four that are not hidden are icon
buttons on the printer's dashboard card, named in their tooltip, so give an action an `Icon`. Set `IsPinnedByDefault`
on the one or two actions people use most, and they are pinned without anyone doing it; a default keeps its place when
users pin more, until they move it, and a default a user unpins stays unpinned on that printer. Pins and hiding are
saved with the printer by the action's id, so keep ids stable; hiding only changes what the app lists, and the agent
still runs a hidden action. `Medium` and `High` actions are confirmed first; show what the action does in `Description`, because the
confirmation repeats it. An action with a `Color` has its icon, name and border drawn in it.

While something is saved about actions the printer no longer offers, edit mode says how many there are, and **Review**
lists them with what is saved about each and clears all of it once the user confirms. Only actions missing from a complete
online list count, so one is never offered because the printer is off. The agent is asked again before clearing; when the
list is incomplete, one of the actions is back or the printer was changed since the review, nothing is cleared. It needs
both `ManagePrinters` and `SendCommands`, because it removes hiding, pins and places as well as customizations, but not
Expert mode.

With Expert mode on, a user who may send commands also customizes one of your actions for a printer from its
right-click menu: its name, description, icon, colour, danger and states (`PrinterActionOverride`). Any danger may be
set, lower too; that is the user's choice. The change and the order are saved with the printer by the action's id and
pushed to its agent (`ApplyPrinterProfilesRequest.ActionSettings`), which applies them, checked with
`PrinterActionOverrideRules`, before it lists the action and before it checks a run. So a lowered danger lets more users
run it, and wider states let it run in them: your connector may get a run in a state it did not declare, and has to
refuse one it cannot do. Values a user does not change follow what you return. Keep action ids stable: changes follow the
id. Saving an order while your connector lists fewer actions, for example because the printer is off, keeps the changes,
hiding and place of the others.

`Icon` names any [Fluent UI System icon](https://icon-sets.iconify.design/fluent/) without its size and style: for
`fluent:arrow-sync-20-regular`, write `arrow-sync`. The app draws it in its own size and style. A name has at most 64
characters, all `a`-`z`, `0`-`9` or `-` (`PrinterActionRules.IsIconName`). The app shows a generic icon for a name it does
not have (an older app may lack a newer icon) or that breaks that rule. `PrinterActionIcons` suggests names for common actions.

The dialogs that customize or write an action offer 25 common icons in a picker, and take any other name typed in. They
pick the states as groups: **Ready** (`Idle`, `Completed`, `Cancelled`, `Failed`), **Printing** (`Preparing`,
`Printing`), **Paused** and **After an error** (`Error`). A set that matches no whole groups, such as `Idle` alone, opens
as the exact states, so saving keeps it as it is. `Offline` and `Connecting` are not offered, and a change saved
there drops them from what your connector declared: without a session no action can run.

An action with parameters asks for their values when it is clicked, in a dialog that also confirms a `Medium` or `High`
action; the agent checks the values again.

#### The printer's own actions

Besides a connector's actions, users can write actions of their own for a printer whose connector takes console
commands (`IConsoleInput`) or runs them itself (`IUserActions`, declared as `ConnectorCapabilities.UserActions`). With Expert
mode on, a user who may send commands adds them on the printer's page under **Actions > New action**; with it off, an
icon in that place says that Expert mode is needed. Such an action is lines of G-code, with `{key}` where a parameter's value goes:

```gcode
M140 S{bed}
M104 S{nozzle}
```

It is saved with the printer and pushed to its agent with the printer's profile (`ApplyPrinterProfilesRequest.ActionSettings`),
and the agent lists it as `PrinterActionSource.UserDefined`. The agent fills it in and sends it line by line through
`IConsoleInput.PrepareActionLineSender`. It defaults to `SendCommandAsync`. Override it to bind the sequence to
one connection across reconnects and to report `UnconfirmedCommandException` if motion may have started,
even on the first line. Implement `IUserActions` when the printer takes G-code but
reports no console, or when it can take an action's lines together: `RunGcodeAsync` then gets all of them in one call.
The Bambu Lab connector does, and sends them as one `gcode_line` command, so a lost connection cannot cut an action short
between two lines. When a printer does not answer, or the connection ends first, throw `UnconfirmedCommandException`: the user is told that the action
may have run. Firmware with Bambu's authorization control refuses it unless Developer Mode is on.
`UserPrinterActionRules` decides what such an action may hold, and both the backend and the agent check it:

- at most 50 commands, each one line of at most 256 characters once filled in;
- at most 8 parameters: numbers with a smallest and a largest value, choices, or text; braces only around a parameter key;
- text and choice values only of letters, digits, `.`, `-` and `_` (at most 64), so a value cannot add a command;
- any danger: `Low` (users who may control prints run it without being asked), `Medium` (they run it after confirming)
  or `High` (only users who may send commands, after confirming);
- an optional colour, six hex digits.

A choice can stand for numbers instead of being sent as written (`UserPrinterAction.ChoiceValues`). A Preheat action
offers `PLA` and `PETG` as its `material`, each with its own temperatures, and the G-code reads them as
`{material.nozzle}` and `{material.bed}`; the editor takes one choice per line, such as `PLA: nozzle=200, bed=60`. Every
choice of the parameter holds the same numbers (at most 8, no larger than 1,000,000), and the G-code may use only those,
never the choice's own name, so a name may hold any text without braces, `:` or `,` (at most 32 characters).

Edit, delete, pin and hide are in the action's right-click menu.

Each run is recorded with the printer's events, with the name of the user who ran it.

## Not available yet

- Installing from a catalog, and updates.
- Loading an installed extension without a restart.
- Out-of-process extensions (Microsoft Store packages).

## Try it: the sample extension

`samples/OctaGrid.Extensions.Sample` is a connector for a simulated printer. It needs no hardware, so it is the quickest
way to try installing, trusting and removing an extension. It also shows what a small connector looks like (settings,
print control, files, three actions, a console that takes commands, moving the axes, setting temperatures, extruding and
editing loaded filament).

1. Build it:
   ```bash
   dotnet build samples/OctaGrid.Extensions.Sample
   ```
   This writes the manifest and creates the package in `samples/OctaGrid.Extensions.Sample/bin/Debug/net11.0/package/`:
   the folder `octagrid-samples.demo-printer` and the same thing zipped as `OctaGrid.Extensions.Sample.octaext`.
2. In OctaGrid open **Settings > Extensions** and choose **Install from file…** (the `.octaext`) or **Install from
   folder…** (the `octagrid-samples.demo-printer` folder). The extension appears as *Needs approval*.
3. Choose **Review…**, read the prompt and **Trust and turn on**. *Demo printer (simulated)* is now active.
4. Add a printer (Printers > add) and pick *Demo printer (simulated)* as its connector. Set *Simulation speed* to **Fast**
   to see a whole print in seconds. Start a file such as `benchy.gcode`, then pause, resume or stop it. Open the printer's page (the open icon on its card) and choose the **Console**
   tab to see the lines the simulated printer writes. To send it commands, turn on **Expert mode** in Settings
   (Settings > Advanced) and try `M105`, `M115` or `G28`; anything else is rejected, which shows how a refused command
   looks.
5. On the **Overview** tab, home the printer and move an axis, click a temperature to set it, extrude once the nozzle
   is hot (at least 170 °C and within 10 °C of its target), and click a slot on the Filament card to change its type and
   colour. Moving before homing, or past the end of an axis, shows how a refused move looks.
6. Choose **Remove** to take it out again. It is turned off at once and its folder is deleted at the next start.

To see the other states, edit the installed copy of `octagrid-extension.json` (in `extensions/octagrid-samples.demo-printer/1.1.0/`)
and restart OctaGrid: set `"host": ">=9.0.0"` for *Incompatible*, or a wrong `"entryType"` for *Failed* after you approve it.
The sample's `host` range starts at the OctaGrid version it was built with, so rebuild it after the version changes.

## Debug logging

With Developer mode on, **Settings > Advanced > Debug logging** adds Debug messages to the application log, at once and
without a restart. In Local mode that includes the agent and the connectors, your extension among them (log through the
`ILoggerFactory` or the context logger). Messages from .NET and framework libraries stay at warnings. Users can share
these logs, so never write secrets, tokens, pairing codes or passwords to them, at any level. In the log file, line
breaks and control characters other than tabs are written as escapes (`\n`), and the lines of an exception start with
`  | `.
