# Glossary

The words OctaGrid's code, UI and docs use, and what each one means. Use these words for these things, and only these. When the code and this list disagree, fix one of them in the same change.

## Workspaces and people

| Term | Meaning | In code |
|---|---|---|
| Workspace | The unit of sharing: its members, printers, agents and places. Local mode has one. | `Workspace` (aggregate root) |
| Member | A user's membership of a workspace, with a role. | `WorkspaceMember` |
| Role | Owner, Admin, Operator or Reader. Decides permissions; never tested directly. | `Role`, `RolePermissions` |
| Permission | What a member may do (`View`, `ControlPrint`, ...). Services and the UI ask for these. | `Permission` |
| Dashboard | The page that shows a workspace's printers, as cards or in their places. Nothing about it is stored in the workspace; how it looks is a setting of the device. | `DashboardsViewModel` |
| Place | Where printers physically stand, such as a rack, a table or a stretch of floor. Its name says which; the app treats all the same. It only says where a printer is, and never affects permissions, routing or which printer takes a job. | `Place` (aggregate root) |
| Row | A line of positions in a place, such as a rack's shelf. The first is shown at the top. | `PlaceRow` |
| Position | A numbered spot in a row, counted from 1 on the left. It holds one printer or is empty. | `PlacedPrinter.Position` |

## Printers

| Term | Meaning | In code |
|---|---|---|
| Printer | A 3D printer as OctaGrid knows it: name, connector, settings, secrets, its agent. Never "device". | `Printer` (aggregate root) |
| Printer state | What a printer is doing, in one vocabulary for every connector: `Offline`, `Connecting`, `Idle`, `Preparing`, `Printing`, `Paused`, `Completed`, `Cancelled`, `Failed` (the job ended badly) and `Error` (the printer is faulted). | `UniversalPrinterState` |
| Printer action | Something a printer can do on request (a light, power, a Klipper macro), listed by its connector per printer and run by id, never as G-code. Each declares its danger and the printer states it may run in. | `PrinterActionDescriptor`, `IPrinterActions` |
| Telemetry | The live snapshot of a printer (state, temperatures, progress), streamed only for printers someone shows. | `PrinterTelemetry` |
| Tool | A head with a nozzle of its own, on a printer that has several (IDEX, toolchanger, dual extruder). Not a spool slot: an AMS or MMU feeds one tool. Klipper's "toolhead" is the whole motion system, not this. | `PrinterTool`, `PrinterTelemetry.Tools` |
| Spool | A loaded filament spool a printer reports, with a stable id, type and colour, the tools it can feed, and whether it is an external one that bypasses the feeder. | `PrinterSpool`, `PrinterTelemetry.Spools` |
| Filament unit | Something that holds spools (an AMS, an external holder, an MMU) with its slots, empty ones included, for showing what is loaded where. Spools are what a print can use; filament units are what is physically in each slot. | `FilamentUnit`, `FilamentSlot`, `PrinterTelemetry.FilamentUnits` |
| Chosen spools | The spool the user picked for each filament of a plate, with the type and colour they saw. Left out when they changed none: the connector then matches the spools itself. | `SpoolChoice`, `PrintStartChoices.Spools` |
| Temperature sensor | One temperature a printer reports: a heater (with a target) or a plain sensor, with a stable id and a role (nozzle, bed, chamber, board, ...). | `TemperatureSensor`, `TemperatureRole`, `PrinterTelemetry.Temperatures` |
| Reading | One sensor's value in a telemetry history sample, keyed by the sensor's id. | `TelemetryReading` |
| Motion | Homing a printer and moving one axis by a set distance from its page, only while it is ready. | `IMotionControl`, `MotionRules`, `MotionAxis` |
| Temperature control | Setting the target of a nozzle or the bed from the printer's page, up to the heater's limit, or turning it off. | `ITemperatureControl`, `TemperatureRules`, `TemperatureSensor.MaxTarget` |
| Extrusion control | Extruding or retracting a fixed length of filament through the active nozzle by hand, only while it is hot and the printer is ready or paused. | `IExtrusionControl`, `ExtrusionRules`, `TemperatureSensor.MinExtrudeTemperature` |
| Filament editing | Setting the type and colour of the filament in a slot from the printer's page, only while the printer is ready. It changes what the printer has noted, not the spool. | `IFilamentEditor`, `FilamentEdit`, `FilamentSlot.Id`, `ConnectorDescriptor.FilamentTypes` |
| Camera | What a printer's connector can show as live pictures, and how they are turned. Off until the user enables it on a device. Klipper and Moonraker call theirs webcams; use that word only inside the connector. | `PrinterCamera`, `ICameraSource` |
| Status | The last printer state the backend kept, from state changes, so it is known without telemetry. | `PrinterStatus`, `PrinterResponse.State` |
| State change | An agent's report that a printer's state changed. Sent for every printer. | `PrinterStateChanged` |
| Print job | One print, from when a printer starts printing a file to its outcome. A print that ran entirely while nothing watched the printer is recorded only when it is the one the printer shows ended and another job was running; earlier ones in that gap are not recorded. | `PrintJob` |
| Print picture | The picture of what a print job printed, kept for the history at a small size (WebP, at most 256 px). Captured from the printer shortly after the start: the started plate's picture when OctaGrid started the print, otherwise the file's. Jobs whose source picture had the same bytes share one. A workspace may keep them for a limited time: older jobs then show none once they have ended, and are kept. | `PrintPicture` |
| File details | What a print job's file says about the print, read from the printer shortly after the start: planned time and filament (grams, and millimetres when the file says), material, colours, and the file's size and modified time. For a file with several plates, the planned values are the printed plate's, so they are left out when that plate is not known. | `PrintJob.RecordFileDetails` |
| Print start | A print OctaGrid asked a printer to start: the file, the plate and start options chosen, and the library file it was sent from, if any. Recorded before the command is sent and taken by the next job of that file on that printer within 30 minutes; a print started at the printer has none. | `PrintStart`, `PrintJob.TakeStart` |
| Library copy | A library file sent to a printer, under its name there, so a print later started from that name is known to come from the library. Forgotten when OctaGrid deletes the file from the printer or uploads another under its name; a job whose printer file turns out to have another size than the printer listed after the send drops the link. | `LibraryFileCopy` |
| Filament used (grams) | Worked out when a print job ends. *Measured* when the printer measured the length used (Moonraker), weighed with the file's own grams per millimetre; *estimated* when it is the planned weight times how far the print got (Bambu). Statistics add the two up apart. | `PrintJob.FilamentUsedGrams` |
| Outcome | How a print job ended: `Completed`, `Failed`, `Cancelled`, or `Unknown` when how it ended was not seen (a print that ended while nothing watched keeps the outcome the printer still shows). | `PrintJobOutcome` |
| Secrets | A printer's write-only settings (API keys, access codes), stored encrypted. | `PrinterSecrets`, `Printer.ProtectedSecrets` |
| Printer profile file | A versioned JSON file of exported printers (name, connector, settings, and secrets and user-written actions only when the user chose to include them), imported again to create them. It holds no ids and no agent. | `PrinterProfilesFile`, `PrinterProfileFilesService` |

## File library

| Term | Meaning | In code |
|---|---|---|
| Library | The files a workspace keeps in OctaGrid, in folders. | `Library` (aggregate root of the folder tree), `LibraryService` |
| Library file | One file in the library. | `LibraryFile` (aggregate root) |
| Folder | A named group of library files and other folders. | `LibraryFolder` |
| Printer file | A file on a printer. | `PrintMetadata` |

## Agents and connectors

| Term | Meaning | In code |
|---|---|---|
| Agent | The process that connects to printers and runs connectors. Local mode runs one in-process. | `Agent`, `AgentWorker` |
| Routing | Sending a user's request about a printer to that printer's agent, and only with the permission it needs. | `PrinterRouting` |
| Profile | What an agent is told about a printer so it can connect: connector, settings and secrets. | `PrinterProfile` |
| Session | An agent's live connection to one printer, created by its connector. | `IPrinterSession`, `PrinterOrchestrator` |
| Connector | The integration that talks to one kind of printer (Moonraker, Bambu Lab). | `IConnector`, `Printer.ConnectorId` |
| Extension | The installable unit that provides connectors. Built-in extensions ship with the app. | `Extension*` |

## Events

| Term | Meaning | In code |
|---|---|---|
| Domain event | A fact an aggregate recorded about itself, delivered after it is saved. | `DomainEvent` |
| Outbox | Where domain events wait, saved with the change that raised them, until delivered. | `OutboxMessage`, `OutboxDispatcher` |
| Notification | Something an agent reports on its own (telemetry, a state change, a console line). | `AgentNotification` |

## Words to avoid

- **Device** for a printer. "Device" appears only where a vendor protocol uses it inside a connector (Bambu Lab's `device/{serial}` MQTT topics).
- **Connection state** for a printer's state.
- **Plugin** for an extension, and **extension** for a connector.
