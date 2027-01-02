using OctaGrid.Extensions.Models;

namespace OctaGrid.Extensions.Abstractions;

/// <summary>Optional capability: control print jobs. Declare <see cref="ConnectorCapabilities.PrintControl"/>.</summary>
public interface IPrintControl
{
    /// <summary>Starts printing a file that is already stored on the printer.</summary>
    Task StartPrintAsync(string fileName, CancellationToken cancellationToken);

    /// <summary>Pauses the current print.</summary>
    Task PausePrintAsync(CancellationToken cancellationToken);

    /// <summary>Resumes a paused print.</summary>
    Task ResumePrintAsync(CancellationToken cancellationToken);

    /// <summary>Cancels the current print.</summary>
    Task StopPrintAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Optional part of <see cref="IPrintControl"/>: what the user chooses when starting a file, such as the plate of a
/// file that has several, or calibration steps. Before a print starts the app asks <see cref="GetStartPlanAsync"/>,
/// shows the plan, and starts with <see cref="StartPrintAsync(string, PrintStartChoices, CancellationToken)"/>.
/// </summary>
public interface IPrintStartOptions
{
    /// <summary>What starting <paramref name="fileName"/> involves: its plates and the start options.</summary>
    Task<PrintStartPlan> GetStartPlanAsync(string fileName, CancellationToken cancellationToken);

    /// <summary>
    /// Starts printing a file with the user's choices. Check them again: a plate that cannot start, or an option value
    /// that is not allowed, is refused with a message for the user. So is a start that would print from other spools than
    /// <see cref="PrintStartChoices.ShownFilaments"/>, when the connector chooses the spools. When the user chose them
    /// (<see cref="PrintStartChoices.Spools"/>), refuse the start unless every filament of the plate has a spool, each
    /// spool still holds what the user saw, and it can feed the filament.
    /// </summary>
    Task StartPrintAsync(string fileName, PrintStartChoices choices, CancellationToken cancellationToken);
}

/// <summary>Optional capability: manage files on the printer. Declare <see cref="ConnectorCapabilities.Files"/>.</summary>
public interface IFileStorage
{
    /// <summary>Lists the printable files stored on the printer.</summary>
    Task<IReadOnlyList<PrintMetadata>> ListFilesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The file on the printer that an upload under this name replaces, or null when there is none. The host asks before an
    /// upload, to name the file to the user, and after one, for its size. Only the name, as the printer gives it, and the
    /// size have to be filled in. The default lists all files and compares names exactly.
    /// Override it when the printer can check a single file, or treats names that differ only in case as the same file.
    /// </summary>
    /// <param name="fileName">The name <see cref="UploadFileAsync"/> gives the file.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="Models.Exceptions.StorageUnavailableException">The printer could not be read. Never return null for this.</exception>
    async Task<PrintMetadata?> FindFileAsync(string fileName, CancellationToken cancellationToken) =>
        (await ListFilesAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(f => string.Equals(f.FileName, fileName, StringComparison.Ordinal));

    /// <summary>Uploads a file to the printer, over a file of the same name if there is one.</summary>
    Task UploadFileAsync(Stream content, string fileName, CancellationToken cancellationToken);

    /// <summary>Deletes a file from the printer.</summary>
    Task DeleteFileAsync(string fileName, CancellationToken cancellationToken);
}

/// <summary>
/// Optional capability: copy a file stored on the printer, so the user can save it. Declare
/// <see cref="ConnectorCapabilities.FileDownload"/>.
/// </summary>
public interface IFileDownload
{
    /// <summary>
    /// Writes the content of a file on the printer to <paramref name="destination"/>, unchanged, from the start to the
    /// end. The host keeps the content in a temporary file until the user has it, and bounds its size. Do not dispose
    /// <paramref name="destination"/>.
    /// </summary>
    /// <param name="fileName">The file, as <see cref="IFileStorage.ListFilesAsync"/> named it.</param>
    /// <param name="destination">Where the content goes.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <exception cref="Models.Exceptions.NotFoundException">The file is not on the printer, or the printer is not connected.</exception>
    /// <exception cref="Models.Exceptions.StorageUnavailableException">The printer could not be read; the user can try again.</exception>
    Task DownloadFileAsync(string fileName, Stream destination, CancellationToken cancellationToken);
}

/// <summary>
/// Optional part of <see cref="IFileStorage"/>: reading what the slicer recorded in a file costs a connector a lot (a
/// read over the network per file), so <see cref="IFileStorage.ListFilesAsync"/> may return only the name, size and
/// date, with <see cref="PrintMetadata.DetailsPending"/> set, and the app asks here for the files it shows.
/// </summary>
public interface IFileDetails
{
    /// <summary>
    /// The full metadata of the named files, in any order. Files that are gone or cannot be read are left out or
    /// returned with what is known, never with <see cref="PrintMetadata.DetailsPending"/> set.
    /// </summary>
    Task<IReadOnlyList<PrintMetadata>> GetFileDetailsAsync(IReadOnlyList<string> fileNames, CancellationToken cancellationToken);
}

/// <summary>Optional capability: thumbnails. Declare <see cref="ConnectorCapabilities.Thumbnails"/>.</summary>
public interface IThumbnails
{
    /// <summary>Returns null when the file has no thumbnail or it could not be fetched.</summary>
    Task<PrintThumbnail?> GetThumbnailAsync(string fileName, CancellationToken cancellationToken);
}

/// <summary>
/// Optional capability: report what the printer writes to its console, such as G-code responses and messages. Declare
/// <see cref="ConnectorCapabilities.Console"/>. The host gives the session a <see cref="IConsoleSink"/> before
/// <see cref="IPrinterSession.RunAsync"/> starts; write each line the printer reports to it. Read-only: this does not
/// let the user send anything to the printer.
/// </summary>
public interface IConsoleOutput
{
    /// <summary>Called once, before the session runs. Lines written to the sink are shown in the printer's console.</summary>
    void SetConsoleSink(IConsoleSink sink);
}

/// <summary>
/// Optional capability: send a command typed by the user to the printer, for example a line of G-code. Declare
/// <see cref="ConnectorCapabilities.ConsoleCommands"/>, and <see cref="ConnectorCapabilities.Console"/> as well so the user
/// sees what the printer answers. The host only calls it for a single line of plain text of reasonable length (see
/// <see cref="ConsoleCommandRules"/>), after the user turned on Expert mode, and shows the command in the console before it is
/// sent.
/// <para>
/// Commands can overlap: the host does not wait for one command to finish before it passes on the next, so that an
/// emergency stop can reach the printer while it is still busy with a long command (homing, heating up). Your
/// implementation has to cope with a call while an earlier one is still running.
/// </para>
/// </summary>
public interface IConsoleInput
{
    /// <summary>
    /// Sends one command to the printer. Return when the printer has accepted it; what it answers goes to the console
    /// through <see cref="IConsoleSink"/>. When the printer rejects the command, or cannot be reached, throw an exception
    /// whose message tells the user what went wrong.
    /// </summary>
    Task SendCommandAsync(string command, CancellationToken cancellationToken);

    /// <summary>Capture the connection for one confirmed sequence without submitting anything.</summary>
    /// <returns>A sender accepting one validated line and a cancellation token. Refuse a replaced connection and
    /// report <see cref="OctaGrid.Extensions.Models.Exceptions.UnconfirmedCommandException"/> if execution may have begun.</returns>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">The printer is disconnected.</exception>
    Func<string, CancellationToken, Task> PrepareActionLineSender() => SendCommandAsync;
}

/// <summary>Where a connector writes the lines the printer reports to its console. Safe to call from any thread.</summary>
public interface IConsoleSink
{
    /// <summary>
    /// Adds text to the console. Text with several lines is split into separate lines, empty lines are skipped, and very
    /// long lines are shortened, so a connector can pass on whatever the printer sent.
    /// </summary>
    void WriteLine(string text);
}

/// <summary>
/// Optional capability: the printer's actions, such as switching its light or running a Klipper macro. Declare
/// <see cref="ConnectorCapabilities.Actions"/>. The host runs only actions on the list <see cref="GetActionsAsync"/>
/// returns, and checks every run against it first (<see cref="PrinterActionRules"/>): the parameters are the declared
/// ones and within their limits, a toggle says the state to switch to, and the printer is in one of the action's
/// <see cref="PrinterActionDescriptor.AvailableStates"/>. For separate physical submissions implement
/// <see cref="IMultiCommandPrinterActions"/> so the agent can repeat its checks between commands.
/// </summary>
public interface IPrinterActions
{
    /// <summary>Whether the current connection has a complete inventory. Return false while discovery is pending or failed.</summary>
    bool IsActionListComplete => true;

    /// <summary>
    /// The actions this printer offers now, with the current state of each toggle. Called before every run, so a
    /// connector that caches discovered actions must invalidate them on firmware changes and failed discovery.
    /// </summary>
    Task<IReadOnlyList<PrinterActionDescriptor>> GetActionsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Runs an action the host checked against <see cref="GetActionsAsync"/>. Return when the printer has accepted it.
    /// When the printer rejects it, or cannot be reached, throw an exception whose message tells the user what went wrong.
    /// Values a parameter passes on to the printer (into a macro call, for example) still have to be written so they
    /// cannot add anything to the command.
    /// </summary>
    Task RunActionAsync(PrinterActionRun run, CancellationToken cancellationToken);

    /// <summary>
    /// Raise when the list <see cref="GetActionsAsync"/> returns has changed, once it is complete (a connector that reads
    /// macros from the printer: after each read), and when a toggle's <see cref="PrinterActionDescriptor.IsOn"/> has changed,
    /// also when something other than the app switched it. Apps that show the printer's actions then read the list
    /// again, so do not raise it for every report of the printer, nor while <see cref="GetActionsAsync"/> builds the list,
    /// which would have them read it without end. The host also tells the backend the action ids, so that
    /// what users changed about an action that is gone is forgotten after a while. A list that never changes need not
    /// raise it.
    /// </summary>
    event EventHandler? ActionsChanged
    {
        add { }
        remove { }
    }
}

/// <summary>
/// Optional capability: run the actions users write for a printer, which are lines of G-code. Declare
/// <see cref="ConnectorCapabilities.UserActions"/>. A session with <see cref="IConsoleInput"/> needs this only to take an
/// action's lines together: without it the host sends them one by one through the console. The host checks every action
/// first: it has one the user saved, the values fit its parameters, and the printer is in one of its states.
/// </summary>
public interface IUserActions
{
    /// <summary>
    /// Runs one action's G-code. Return when the printer has accepted it. When the printer rejects it, or cannot be
    /// reached, throw an exception whose message tells the user what went wrong; when it does not answer, so that nobody
    /// knows, throw <see cref="OctaGrid.Extensions.Models.Exceptions.UnconfirmedCommandException"/>.
    /// </summary>
    /// <param name="commands">
    /// The commands in order, at least one, each a single line of plain text that <see cref="ConsoleCommandRules"/> accepts.
    /// </param>
    /// <param name="cancellationToken">Stops waiting for the printer. What it already accepted runs to its end.</param>
    Task RunGcodeAsync(IReadOnlyList<string> commands, CancellationToken cancellationToken);
}

/// <summary>
/// Optional capability: home the printer and move its axes by hand. Declare <see cref="ConnectorCapabilities.Motion"/>.
/// The host calls it only when <see cref="MotionRules.CanMoveIn"/> accepts the printer's state, not while
/// <see cref="PrinterTelemetry.IsChangingFilament"/> is set, only with a move that <see cref="MotionRules.IsAllowed"/>
/// accepts, and one command at a time per printer. Each method returns when the printer has accepted the command. Never send a command again when it may already have been taken.
/// </summary>
public interface IMotionControl
{
    /// <summary>Homes all axes.</summary>
    /// <param name="cancellationToken">Stops waiting for the printer.</param>
    /// <exception cref="Models.Exceptions.NotFoundException">The printer is not connected.</exception>
    /// <exception cref="Models.Exceptions.ValidationException">The printer refused; the message is for the user.</exception>
    /// <exception cref="Models.Exceptions.UnconfirmedCommandException">The printer may or may not have taken it.</exception>
    Task HomeAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Moves one axis relative to where it is. Send it as one command that also leaves the printer's positioning mode
    /// as it was.
    /// </summary>
    /// <param name="axis">The axis.</param>
    /// <param name="distanceMm">The signed distance in millimetres.</param>
    /// <param name="cancellationToken">Stops waiting for the printer.</param>
    /// <exception cref="Models.Exceptions.NotFoundException">The printer is not connected.</exception>
    /// <exception cref="Models.Exceptions.ValidationException">
    /// The printer refused, or the move is not safe now (the axis is not homed); the message is for the user.
    /// </exception>
    /// <exception cref="Models.Exceptions.UnconfirmedCommandException">The printer may or may not have taken it.</exception>
    Task MoveAsync(MotionAxis axis, double distanceMm, CancellationToken cancellationToken);
}

/// <summary>
/// Optional capability: set the target temperatures of the printer's heaters. Declare
/// <see cref="ConnectorCapabilities.TemperatureControl"/> and report <see cref="TemperatureSensor.MaxTarget"/> for every
/// heater that can be set. The host calls it only when <see cref="TemperatureRules.CanSetIn"/> accepts the printer's state
/// and not while <see cref="PrinterTelemetry.IsChangingFilament"/> is set.
/// </summary>
public interface ITemperatureControl
{
    /// <summary>
    /// Sets one heater's target and returns when the printer has accepted it, without waiting until the heater is hot.
    /// Never send the command again when it may already have been taken. Do not wait here for a lock that is held while
    /// calling <see cref="ITelemetrySink.Send"/>: the host handles one of the two at a time, so both would wait forever.
    /// </summary>
    /// <param name="sensorId">The <see cref="TemperatureSensor.Id"/> of a heater in the last snapshot.</param>
    /// <param name="celsius">The target in °C, at most the heater's <see cref="TemperatureSensor.MaxTarget"/>; 0 turns it off.</param>
    /// <param name="cancellationToken">Stops waiting for the printer.</param>
    /// <exception cref="Models.Exceptions.NotFoundException">The printer is not connected.</exception>
    /// <exception cref="Models.Exceptions.ValidationException">
    /// The printer refused, or has no such heater, or the target is over its limit; the message is for the user.
    /// </exception>
    /// <exception cref="Models.Exceptions.UnconfirmedCommandException">The printer may or may not have taken it.</exception>
    Task SetTemperatureAsync(string sensorId, int celsius, CancellationToken cancellationToken);
}

/// <summary>
/// Optional capability: extrude and retract filament by hand. Declare <see cref="ConnectorCapabilities.Extrusion"/> and
/// report <see cref="TemperatureSensor.MinExtrudeTemperature"/> for every nozzle that supports it. The host calls it only
/// for the <see cref="ExtrusionRules.ActiveNozzle"/>, when <see cref="ExtrusionRules.CanExtrudeIn"/> accepts the printer's
/// state and <see cref="ExtrusionRules.IsHotEnough"/> accepts the nozzle. It does not call it while
/// <see cref="PrinterTelemetry.IsChangingFilament"/> is set or an earlier call to it or to <see cref="IMotionControl"/> is
/// still running.
/// </summary>
public interface IExtrusionControl
{
    /// <summary>
    /// Moves filament and returns when the printer has accepted the command. Send one command that preserves the printer's
    /// extrusion mode, and do not repeat it when the printer may already have accepted it. Do not wait for a lock that is
    /// held while calling <see cref="ITelemetrySink.Send"/>: the host serializes the two calls, so this would deadlock.
    /// </summary>
    /// <param name="sensorId">The <see cref="TemperatureSensor.Id"/> of the active nozzle in the last snapshot.</param>
    /// <param name="distanceMm">
    /// The length in millimetres that <see cref="ExtrusionRules.IsAllowed"/> accepts; negative to retract.
    /// </param>
    /// <param name="cancellationToken">Stops waiting for the printer.</param>
    /// <exception cref="Models.Exceptions.NotFoundException">The printer is not connected.</exception>
    /// <exception cref="Models.Exceptions.ActionUnavailableException">The nozzle is no longer the active one.</exception>
    /// <exception cref="Models.Exceptions.ValidationException">The printer refused; the message is for the user.</exception>
    /// <exception cref="Models.Exceptions.UnconfirmedCommandException">The printer may or may not have taken it.</exception>
    Task ExtrudeAsync(string sensorId, int distanceMm, CancellationToken cancellationToken);
}

/// <summary>
/// Optional capability: set the type and colour of the filament in a slot. Declare
/// <see cref="ConnectorCapabilities.FilamentEditing"/>, list the types in <see cref="ConnectorDescriptor.FilamentTypes"/> and
/// set <see cref="FilamentSlot.Id"/> on every slot that can be changed. The host calls it only when
/// <see cref="MotionRules.CanMoveIn"/> accepts the printer's state, not while
/// <see cref="PrinterTelemetry.IsChangingFilament"/> is set, only when the last snapshot's slot holds what the user saw, and
/// one edit at a time per printer.
/// </summary>
public interface IFilamentEditor
{
    /// <summary>
    /// Sets the filament and returns when the printer has accepted it. Report the change only once the printer does. Check
    /// <see cref="FilamentEdit.IsFor"/> again against the newest report, and do not repeat a command the printer may already
    /// have accepted. Do not wait for a lock that is held while calling <see cref="ITelemetrySink.Send"/>: the host serializes
    /// the two calls, so this would deadlock.
    /// </summary>
    /// <param name="edit">
    /// What to set. The colour is six hex digits, and the type is in the connector's list or null. Null keeps the slot's type
    /// with everything else the printer knows about that filament.
    /// </param>
    /// <param name="cancellationToken">Stops waiting for the printer.</param>
    /// <exception cref="Models.Exceptions.NotFoundException">The printer is not connected.</exception>
    /// <exception cref="Models.Exceptions.ConflictException">The slot no longer holds what the user saw.</exception>
    /// <exception cref="Models.Exceptions.ValidationException">The printer or the slot cannot take it; the message is for the user.</exception>
    /// <exception cref="Models.Exceptions.UnconfirmedCommandException">The printer may or may not have taken all of it.</exception>
    Task EditFilamentAsync(FilamentEdit edit, CancellationToken cancellationToken);
}

/// <summary>
/// Optional capability: show the printer's camera as a series of JPEG pictures. Declare
/// <see cref="ConnectorCapabilities.Camera"/>.
/// </summary>
public interface ICameraSource
{
    /// <summary>
    /// The camera to show, or null when this printer has none the connector can show. Asked when the printer's page opens,
    /// also while the user has the camera off, so do not connect to the camera here.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="Models.Exceptions.NotFoundException">The printer is not connected, so it is not known yet.</exception>
    Task<PrinterCamera?> GetCameraAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Connects to the camera and yields each picture as it arrives, until the caller stops. The host runs one stream per
    /// printer however many clients watch, stops it when nobody does, and starts it again when it ended and somebody still
    /// watches, so do not reconnect here. Bound what is read by <see cref="CameraFrameRules.MaxBytes"/>, and fail when no
    /// picture arrives for about 15 seconds: the host gives up on the camera after 30.
    /// </summary>
    /// <param name="cancellationToken">Ends the stream and closes the connection.</param>
    /// <returns>The pictures. The host drops those that <see cref="CameraFrameRules.IsAcceptable"/> refuses.</returns>
    /// <exception cref="Models.Exceptions.CameraUnavailableException">The camera sends no pictures; the message is for the user.</exception>
    /// <exception cref="Models.Exceptions.NotFoundException">The printer is not connected.</exception>
    IAsyncEnumerable<byte[]> StreamCameraAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Optional capability of the <see cref="IConnector"/> itself (not of a session): find printers on the
/// network. Declare <see cref="ConnectorCapabilities.Discovery"/>.
/// </summary>
public interface IPrinterDiscovery
{
    /// <summary>Scans the network and yields printers as they are found, until the timeout or cancellation.</summary>
    IAsyncEnumerable<DiscoveredPrinter> ScanAsync(DiscoveryOptions options, CancellationToken cancellationToken);
}

/// <summary>Options for a network scan.</summary>
/// <param name="Timeout">How long the scan may run.</param>
/// <param name="NetworkInterfaces">Interfaces to scan; empty means all private networks.</param>
public sealed record DiscoveryOptions(TimeSpan Timeout, IReadOnlyList<string> NetworkInterfaces);

/// <summary>Checks a mutable connector definition again at command submission. Required for discovered actions.</summary>
public interface IVerifiedPrinterActions : IPrinterActions
{
    /// <summary>Submit only against the original connector definition checked by the agent.</summary>
    /// <param name="expected">The unmodified descriptor from the current lookup.</param>
    /// <param name="run">The checked inputs and confirmation.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>Completes when accepted.</returns>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ActionChangedException">The definition is stale or unavailable before submission.</exception>
    Task RunVerifiedActionAsync(PrinterActionDescriptor expected, PrinterActionRun run, CancellationToken cancellationToken);
}

/// <summary>For sessions that resolve an execution target beyond the saved printer address and serial number.</summary>
public interface IPrinterActionTarget
{
    /// <summary>Identifies the stable target without credentials, connection ids or live toggle values.</summary>
    /// <param name="actionId">The action, including user actions.</param>
    /// <returns>A stable identifier, or null when the target cannot be verified.</returns>
    string? GetActionTarget(string actionId);

    /// <summary>Check the target and start submission atomically with respect to target replacement.</summary>
    /// <param name="actionId">The action being dispatched.</param>
    /// <param name="target">The identity checked by the agent.</param>
    /// <param name="submit">Starts the checked command. Invoke at most once, synchronously before returning.</param>
    /// <returns>The submission task.</returns>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ActionChangedException">The target changed before submission.</exception>
    Task DispatchAsync(string actionId, string target, Func<Task> submit);
}

/// <summary>Built-in actions that require multiple separately accepted commands.</summary>
public interface IMultiCommandPrinterActions : IPrinterActions
{
    /// <summary>Capture the commands and connection without performing any I/O or sending a command.</summary>
    /// <param name="run">Validated action and requested values.</param>
    /// <returns>A nonempty ordered sequence. Each delegate submits one command at most once and completes on acceptance.</returns>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.NotFoundException">No connection is available.</exception>
    IReadOnlyList<Func<CancellationToken, Task>> PrepareCommands(PrinterActionRun run);
}
