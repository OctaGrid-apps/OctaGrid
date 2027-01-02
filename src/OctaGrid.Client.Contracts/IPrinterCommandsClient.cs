using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Messaging;

using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Contracts;

public interface IPrinterCommandsClient
{
    /// <summary>
    /// The connectors an agent offers to add printers with, including their settings and capabilities. Each agent has
    /// its own set, because extensions are installed per agent.
    /// </summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.AgentUnavailableException">The agent cannot be reached.</exception>
    Task<IReadOnlyList<ConnectorDescriptor>> GetConnectorsAsync(Guid agentId, CancellationToken cancellationToken);

    /// <summary>
    /// The connectors of every agent of a workspace in one call. An agent that is offline is described as it was when it
    /// was last connected; one the backend does not know yet has no list.
    /// </summary>
    Task<IReadOnlyList<AgentConnectorsResponse>> GetWorkspaceConnectorsAsync(Guid workspaceId, CancellationToken cancellationToken);

    Task DeleteFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken);

    /// <summary>
    /// The content of a file on a printer whose connector declares <see cref="ConnectorCapabilities.FileDownload"/>. The
    /// whole file is copied from the printer before this returns, so it can take a while. The caller disposes the stream,
    /// which reads only asynchronously and cannot tell its length.
    /// </summary>
    Task<Stream> OpenFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken);

    /// <summary>
    /// The printer's camera, or null when it has none. Only printers whose connector declares
    /// <see cref="ConnectorCapabilities.Camera"/> can have one. Asking does not connect to the camera.
    /// </summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">The printer is not connected, so its camera is unknown.</exception>
    Task<PrinterCamera?> GetCameraAsync(Guid printerId, CancellationToken cancellationToken);

    /// <summary>
    /// Streams the pictures of the printer's camera, each a JPEG, as they arrive. The camera is connected only while
    /// the stream is read. The stream ends only on failure or through <paramref name="cancellationToken"/>; the caller
    /// decides whether to retry.
    /// </summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.CameraUnavailableException">The camera sends no pictures.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">The printer is not connected.</exception>
    IAsyncEnumerable<byte[]> WatchCameraAsync(Guid printerId, CancellationToken cancellationToken);

    /// <summary>
    /// What a printer wrote to its console, oldest first. Pass the sequence of the last line already shown as
    /// <paramref name="afterSequence"/> to get only what came after it, or null for the newest lines. Only printers whose
    /// connector declares <see cref="ConnectorCapabilities.Console"/> have any.
    /// </summary>
    Task<ConsolePage> GetPrinterConsoleAsync(Guid printerId, long? afterSequence, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// What happened to a printer, oldest first. Pass the sequence of the last event already shown as
    /// <paramref name="afterSequence"/> to get only what came after it, or null for the newest events. The page says
    /// when events were lost because the agent keeps a bounded history.
    /// </summary>
    Task<PrinterEventPage> GetPrinterEventsAsync(Guid printerId, long? afterSequence, int limit, CancellationToken cancellationToken);

    Task<IReadOnlyList<PrintMetadata>> GetPrinterFilesAsync(Guid printerId, CancellationToken cancellationToken);

    /// <summary>
    /// The full metadata of files <see cref="GetPrinterFilesAsync"/> returned with
    /// <see cref="PrintMetadata.DetailsPending"/> set, in any order. Ask for the files on screen, a few at a time.
    /// </summary>
    Task<IReadOnlyList<PrintMetadata>> GetPrinterFileDetailsAsync(Guid printerId, IReadOnlyList<string> fileNames, CancellationToken cancellationToken);

    Task<PrintThumbnail?> GetThumbnailAsync(Guid printerId, string fileName, CancellationToken cancellationToken);

    /// <summary>
    /// Homes all axes of a printer that is ready (<see cref="MotionRules.CanMoveIn"/>) and not changing filament.
    /// </summary>
    Task HomePrinterAsync(Guid printerId, CancellationToken cancellationToken);

    /// <summary>Moves one axis of a printer that is ready and not changing filament, within <see cref="MotionRules"/>.</summary>
    Task MovePrinterAsync(Guid printerId, MotionAxis axis, double distanceMm, CancellationToken cancellationToken);

    /// <summary>
    /// Sets one heater's target within its <see cref="TemperatureSensor.MaxTarget"/>, while <see cref="TemperatureRules.CanSetIn"/>
    /// allows it and the printer is not changing filament. Returns once the printer took it, not once the heater is hot.
    /// </summary>
    Task SetTemperatureAsync(Guid printerId, string sensorId, int celsius, CancellationToken cancellationToken);

    /// <summary>
    /// Extrudes filament through a nozzle within <see cref="ExtrusionRules"/>; a negative length retracts it. Refused when
    /// the nozzle is not active or not hot enough, or while the printer changes filament.
    /// </summary>
    Task ExtrudeFilamentAsync(Guid printerId, string sensorId, int distanceMm, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the type and colour of the filament in a slot. Refused unless the printer is ready, while it changes filament, and
    /// with a <see cref="Extensions.Models.Exceptions.ConflictException"/> when the slot no longer holds what the user saw.
    /// </summary>
    Task EditFilamentAsync(Guid printerId, FilamentEdit edit, CancellationToken cancellationToken);

    Task PausePrintJobAsync(Guid printerId, CancellationToken cancellationToken);

    Task ResumePrintJobAsync(Guid printerId, CancellationToken cancellationToken);

    /// <summary>
    /// Trusts what the printer identifies itself with now, so it is connected again. Pass the
    /// <see cref="PrinterCondition.IdentityToTrust"/> the user was shown; any other is refused.
    /// </summary>
    Task TrustPrinterIdentityAsync(Guid printerId, string identity, CancellationToken cancellationToken);

    /// <summary>
    /// Sends a command the user typed (one line, see <see cref="ConsoleCommandRules"/>) to a printer whose connector
    /// declares <see cref="ConnectorCapabilities.ConsoleCommands"/>. It can change or stop what the printer is doing, so
    /// clients call it only after the user turned on Expert mode. What the printer answers appears in its console.
    /// </summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ValidationException">The command is not acceptable, or the printer cannot take commands.</exception>
    Task SendConsoleCommandAsync(Guid printerId, string command, CancellationToken cancellationToken);

    /// <summary>
    /// The actions a printer offers now, such as switching its light or running a macro, with the state of each toggle and
    /// what is saved about how they are shown. No actions when its connector does not declare
    /// <see cref="ConnectorCapabilities.Actions"/>. It asks the printer's agent; when only what is saved can have changed,
    /// use <see cref="GetPrinterActionPreferencesAsync"/>.
    /// </summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ValidationException">The printer has no agent.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.AgentUnavailableException">The agent cannot be reached or did not answer in time.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ForbiddenException">The user may not see the printer.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">There is no such printer, or it is not connected.</exception>
    Task<OfferedPrinterActions> GetPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken);

    /// <summary>
    /// What is saved about how a printer's actions are shown, its own and its connector's: which are pinned
    /// (<see cref="PrinterActionPins.Resolve"/> adds the ones the connector pins by default) and hidden, and what users
    /// changed about them. It does not ask the printer's agent, so it also answers while the printer is off.
    /// </summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ForbiddenException">The user may not see the printer.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">There is no such printer.</exception>
    Task<PrinterActionPreferences> GetPrinterActionPreferencesAsync(Guid printerId, CancellationToken cancellationToken);

    /// <summary>
    /// Runs the displayed revision with the chosen parameter values and requested toggle state.
    /// Copy the revision before opening a dialog. A <see cref="PrinterActionDanger.High"/> action needs the permission to send commands, the
    /// others the permission to control prints. Clients confirm the run as its danger requires before they call this.
    /// </summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ForbiddenException">The user may not run the action.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ValidationException">The values do not fit the action.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ActionUnavailableException">The printer is not in one of the action's states.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.UnconfirmedCommandException">The printer did not say whether it took the action.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">The printer is not connected, or has no such action.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ActionChangedException">Refresh the list and ask again. Never retry automatically.</exception>
    Task RunPrinterActionAsync(Guid printerId, PrinterActionRun run, CancellationToken cancellationToken);

    /// <summary>The actions users wrote for a printer, with their G-code, in their order.</summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ForbiddenException">The user may not send commands to the printer.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">There is no such printer.</exception>
    Task<IReadOnlyList<UserPrinterAction>> GetUserPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken);

    /// <summary>
    /// Adds an action (its id is <see cref="Guid.Empty"/>) or replaces the printer's action with that id. The printer's
    /// agent offers it once it has the change.
    /// </summary>
    /// <returns>The saved action, with its id.</returns>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ValidationException">The action breaks a rule of <see cref="UserPrinterActionRules"/>.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ForbiddenException">The user may not send commands to the printer.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">There is no such printer or action.</exception>
    Task<UserPrinterAction> SaveUserPrinterActionAsync(Guid printerId, UserPrinterAction action, CancellationToken cancellationToken);

    /// <summary>Removes one of the actions users wrote for a printer.</summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ForbiddenException">The user may not send commands to the printer.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">There is no such printer or action.</exception>
    Task DeleteUserPrinterActionAsync(Guid printerId, Guid actionId, CancellationToken cancellationToken);

    /// <summary>Hides one of a printer's actions from everyone, or shows it again.</summary>
    /// <param name="printerId">The printer.</param>
    /// <param name="actionId">The id under which the printer offers the action.</param>
    /// <param name="hidden">True to hide it.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ValidationException">The printer hides as many actions as it may.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ForbiddenException">The user may not manage the printer.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">There is no such printer.</exception>
    Task SetPrinterActionHiddenAsync(Guid printerId, string actionId, bool hidden, CancellationToken cancellationToken);

    /// <summary>Saves which of a printer's actions are pinned and unpinned for everyone, in place of what was saved before.</summary>
    /// <param name="printerId">The printer.</param>
    /// <param name="pins">The pinned actions, first to last, and the unpinned defaults.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ValidationException">The pins have an action twice, or too many.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ConflictException">The printer changed since the pins were read.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ForbiddenException">The user may not manage the printer.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">There is no such printer.</exception>
    Task SetPinnedPrinterActionsAsync(Guid printerId, PrinterActionPins pins, CancellationToken cancellationToken);

    /// <summary>
    /// Saves what the user changed about one of a printer's actions, in place of an earlier change of it; a change that
    /// keeps everything resets the action. It reaches the printer's agent a moment after the call returns.
    /// </summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ValidationException">The change breaks a rule of <see cref="PrinterActionOverrideRules"/>.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ForbiddenException">The user may not send commands to the printer.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">There is no such printer.</exception>
    Task SavePrinterActionOverrideAsync(Guid printerId, PrinterActionOverride change, CancellationToken cancellationToken);

    /// <summary>Forgets what users changed about one of a printer's actions, so it is as its connector says.</summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ForbiddenException">The user may not send commands to the printer.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">There is no such printer.</exception>
    Task ResetPrinterActionOverrideAsync(Guid printerId, string actionId, CancellationToken cancellationToken);

    /// <summary>
    /// Puts a printer's actions in this order, for everyone. List every action the printer offers now. An action left out,
    /// for example because the printer is off, keeps its place, what users changed about it and whether they hid it.
    /// </summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ValidationException">The order lists an action twice, or too many.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ForbiddenException">The user may not manage the printer.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">There is no such printer.</exception>
    Task SetPrinterActionOrderAsync(Guid printerId, IReadOnlyList<string> actionIds, CancellationToken cancellationToken);

    /// <summary>
    /// The actions a printer no longer offers (renamed or removed macros) for which something is still saved: what users
    /// changed about them, whether they are hidden or pinned, and their place. An action is listed only after the printer
    /// left it out of a complete list while online, never because the printer is off.
    /// </summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ForbiddenException">The user may not both manage the printer and send commands to it.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">There is no such printer.</exception>
    Task<MissingPrinterActions> GetMissingPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken);

    /// <summary>
    /// Forgets everything saved about these actions, for everyone, once the printer confirms that it offers none of them.
    /// Clears all of them or none.
    /// </summary>
    /// <param name="printerId">The printer.</param>
    /// <param name="actionIds">The ids of the actions the user agreed to clear, from <see cref="GetMissingPrinterActionsAsync"/>.</param>
    /// <param name="printerVersion">The <see cref="MissingPrinterActions.PrinterVersion"/> the user reviewed.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ConflictException">One of them is not missing any more, or the printer was changed since the user reviewed them.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ValidationException">The printer has no agent, or cannot list all its actions now.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.AgentUnavailableException">The agent cannot be reached or did not answer in time.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ForbiddenException">The user may not both manage the printer and send commands to it.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">There is no such printer, or it is not connected.</exception>
    Task ClearMissingPrinterActionsAsync(Guid printerId, IReadOnlyList<string> actionIds, long printerVersion, CancellationToken cancellationToken);

    /// <summary>
    /// What starting a file involves: the plates to choose from and the connector's start options. Null when the
    /// printer's connector offers no choices; the file then starts with <see cref="StartPrintJobAsync"/> as it is.
    /// </summary>
    Task<PrintStartPlan?> GetPrintStartPlanAsync(Guid printerId, string fileName, CancellationToken cancellationToken);

    /// <summary>Starts a file, with what the user chose from its start plan, or null for the connector's defaults.</summary>
    Task StartPrintJobAsync(Guid printerId, string fileName, PrintStartChoices? choices, CancellationToken cancellationToken);

    Task StopPrintJobAsync(Guid printerId, CancellationToken cancellationToken);

    /// <param name="workspaceId">The workspace a new printer is created in.</param>
    /// <param name="settings">The settings entered for the printer, including secrets, by the keys the connector declared.</param>
    /// <param name="printerId">
    /// The saved printer being edited, or null for a new one. Saved secrets cannot be read by a client, so for a
    /// saved printer the secrets the user left empty are filled in from what is saved.
    /// </param>
    /// <param name="agentId">
    /// The agent that will run a new printer, and so tests it; null for the agent the printer would be created
    /// with (the workspace's only agent). A saved printer that has an agent is always tested by its own agent.
    /// </param>
    Task<ConnectionTestResult> TestConnectionAsync(
        Guid workspaceId,
        string connectorId,
        IReadOnlyDictionary<string, string> settings,
        Guid? printerId,
        Guid? agentId,
        CancellationToken cancellationToken);

    /// <summary>
    /// The printers found on the network for a new printer to be created from. The agent scans for a few seconds,
    /// so this takes that long.
    /// </summary>
    /// <param name="workspaceId">The workspace a new printer is created in.</param>
    /// <param name="agentId">
    /// The agent that will run a new printer, and so looks on its network; null for the workspace's only agent.
    /// </param>
    Task<IReadOnlyList<DiscoveredPrinter>> DiscoverPrintersAsync(Guid workspaceId, Guid? agentId, CancellationToken cancellationToken);

    /// <summary>Stores a file on the printer.</summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.FileExistsException">
    /// The printer has a file of this name and <paramref name="overwrite"/> is false. The printer's file is unchanged, but
    /// <paramref name="stream"/> may have been read.
    /// </exception>
    Task UploadFileAsync(Guid printerId, Stream stream, string fileName, bool overwrite, CancellationToken cancellationToken);
}
