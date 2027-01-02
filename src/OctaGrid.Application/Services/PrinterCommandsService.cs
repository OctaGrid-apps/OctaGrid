using System.Runtime.CompilerServices;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Authorization;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Secrets;
using OctaGrid.Application.Validation;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Permissions;

namespace OctaGrid.Application.Services;

/// <summary>
/// What a user asks of a printer. Every call checks that the user may use the printer, then goes over the
/// <see cref="IAgentLink"/> to the agent the printer is assigned to and to no other.
/// </summary>
public sealed class PrinterCommandsService
{
    private static readonly FileDetailsRequestValidator FileDetailsValidator = new();
    private static readonly PrinterFileNameValidator FileNameValidator = new();
    private static readonly PrinterUploadNameValidator UploadNameValidator = new();
    private static readonly PrinterLogPageValidator LogPageValidator = new();
    private static readonly ConnectionTestValidator ConnectionTestValidator = new();
    private static readonly PrinterIdentityValidator IdentityValidator = new();
    private static readonly PrinterActionRunValidator ActionRunValidator = new();
    private static readonly PrintStartChoicesValidator StartChoicesValidator = new();

    private readonly WorkspaceAccess _access;
    private readonly AgentConnectors _connectors;
    private readonly IAgentLink _link;
    private readonly PrinterRouting _routing;
    private readonly PrinterSecretStore _secrets;
    private readonly PrintStartRecords _starts;

    public PrinterCommandsService(
        WorkspaceAccess access, PrinterRouting routing, PrinterSecretStore secrets, IAgentLink link, AgentConnectors connectors, PrintStartRecords starts)
    {
        _access = access;
        _starts = starts;
        _routing = routing;
        _secrets = secrets;
        _link = link;
        _connectors = connectors;
    }

    /// <summary>
    /// The connectors an agent offers, with their settings and capabilities. Each agent has its own set, because
    /// extensions are installed per agent.
    /// </summary>
    /// <exception cref="NotFoundException">There is no such agent.</exception>
    /// <exception cref="AgentUnavailableException">The agent cannot be reached.</exception>
    public async Task<IReadOnlyList<ConnectorDescriptor>> GetConnectors(Guid userId, Guid agentId, CancellationToken cancellationToken)
    {
        await _access.RequireForAgent(userId, agentId, Permission.View, cancellationToken);
        return await _connectors.GetAsync(agentId, cancellationToken);
    }

    /// <summary>
    /// The connectors of every agent of the workspace, in one read. Unlike <see cref="GetConnectors"/>, an agent that is
    /// offline is described as it was before, and one that is not known yet does not fail the others.
    /// </summary>
    public async Task<IReadOnlyList<AgentConnectorsResponse>> GetWorkspaceConnectors(Guid userId, Guid workspaceId, CancellationToken cancellationToken)
    {
        var agentIds = await _routing.AgentsIn(userId, workspaceId, Permission.View, cancellationToken);
        return await Task.WhenAll(agentIds.Select(async id => new AgentConnectorsResponse(id, await _connectors.FindAsync(id, cancellationToken))));
    }

    public async Task DeleteFile(Guid userId, Guid printerId, string fileName, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.ManageFiles, cancellationToken);
        FileNameValidator.ValidateOrThrow(fileName);
        await _link.SendAsync(agentId, new DeletePrinterFileRequest(printerId, fileName), cancellationToken);
        await _starts.ForgetCopyAsync(printerId, fileName);
    }

    /// <summary>
    /// Opens a file on the printer for reading. The agent copies the whole file from the printer first, so a file that
    /// cannot be read fails here. Dispose the stream; disposing it before its end discards the rest on the agent.
    /// </summary>
    /// <exception cref="NotFoundException">The printer is not connected, or the file is not on it.</exception>
    /// <exception cref="ValidationException">The printer's connector cannot download files, or the file is too large.</exception>
    public async Task<Stream> OpenFile(Guid userId, Guid printerId, string fileName, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.ManageFiles, cancellationToken);
        FileNameValidator.ValidateOrThrow(fileName);
        return await _link.DownloadAsync(agentId, new DownloadPrinterFileRequest(printerId, fileName), cancellationToken);
    }

    public async Task<ConsolePage> GetConsole(Guid userId, Guid printerId, long? afterSequence, int limit, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.View, cancellationToken);
        LogPageValidator.ValidateOrThrow(new PrinterLogPage(afterSequence, limit));
        return (await _link.SendAsync(agentId, new GetPrinterConsoleRequest(printerId, afterSequence, limit), cancellationToken)).Page;
    }

    public async Task<PrinterEventPage> GetEvents(Guid userId, Guid printerId, long? afterSequence, int limit, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.View, cancellationToken);
        LogPageValidator.ValidateOrThrow(new PrinterLogPage(afterSequence, limit));
        return (await _link.SendAsync(agentId, new GetPrinterEventsRequest(printerId, afterSequence, limit), cancellationToken)).Page;
    }

    public async Task<IReadOnlyList<PrintMetadata>> GetFiles(Guid userId, Guid printerId, CancellationToken cancellationToken) =>
        (await _link.SendAsync(await AgentOf(userId, printerId, Permission.View, cancellationToken), new ListPrinterFilesRequest(printerId), cancellationToken)).Files;

    /// <summary>The full metadata of files the listing returned with <see cref="PrintMetadata.DetailsPending"/> set.</summary>
    public async Task<IReadOnlyList<PrintMetadata>> GetFileDetails(
        Guid userId, Guid printerId, IReadOnlyList<string> fileNames, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.View, cancellationToken);
        FileDetailsValidator.ValidateOrThrow(fileNames);
        return (await _link.SendAsync(agentId, new GetPrinterFileDetailsRequest(printerId, fileNames), cancellationToken)).Files;
    }

    public async Task<PrintThumbnail?> GetThumbnail(Guid userId, Guid printerId, string fileName, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.View, cancellationToken);
        FileNameValidator.ValidateOrThrow(fileName);
        return (await _link.SendAsync(agentId, new GetPrintThumbnailRequest(printerId, fileName), cancellationToken)).Thumbnail;
    }

    /// <summary>The printer's camera, or null when it has none. Does not connect to the camera.</summary>
    /// <exception cref="NotFoundException">The printer is not connected.</exception>
    /// <exception cref="ValidationException">The printer's connector cannot show cameras.</exception>
    public async Task<PrinterCamera?> GetCamera(Guid userId, Guid printerId, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.View, cancellationToken);
        return (await _link.SendAsync(agentId, new GetPrinterCameraRequest(printerId), cancellationToken)).Camera;
    }

    /// <summary>
    /// Streams the pictures of the printer's camera, each a JPEG, for as long as they are read. The permission is
    /// checked once, on this call, as for <see cref="OpenFile"/>. A slow reader receives only the newest pictures.
    /// </summary>
    /// <returns>The pictures. Reading them fails with the agent's error, such as <see cref="CameraUnavailableException"/>.</returns>
    public async Task<IAsyncEnumerable<byte[]>> WatchCamera(Guid userId, Guid printerId, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.View, cancellationToken);
        return ReadCameraAsync(_link, agentId, printerId, cancellationToken);
    }

    // Static, because the stream outlives this scoped service.
    private static async IAsyncEnumerable<byte[]> ReadCameraAsync(
        IAgentLink link, Guid agentId, Guid printerId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long? seen = null;
        while (true)
        {
            var frame = await link.SendAsync(agentId, new GetCameraFrameRequest(printerId, seen), cancellationToken);
            seen = frame.Sequence;
            yield return frame.Jpeg;
        }
    }

    public async Task HomePrinter(Guid userId, Guid printerId, CancellationToken cancellationToken) =>
        await _link.SendAsync(await AgentOf(userId, printerId, Permission.ControlPrint, cancellationToken), new HomePrinterRequest(printerId), cancellationToken);

    public async Task MovePrinter(Guid userId, Guid printerId, MotionAxis axis, double distanceMm, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.ControlPrint, cancellationToken);
        if (!MotionRules.IsAllowed(axis, distanceMm))
        {
            throw new ValidationException(nameof(distanceMm), "This move is not allowed.");
        }

        await _link.SendAsync(agentId, new MovePrinterRequest(printerId, axis, distanceMm), cancellationToken);
    }

    /// <param name="sensorId">The heater's <see cref="TemperatureSensor.Id"/>.</param>
    /// <param name="celsius">The target in °C; 0 turns the heater off. The agent also checks the heater's own limit.</param>
    public async Task SetTemperature(Guid userId, Guid printerId, string sensorId, int celsius, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.ControlPrint, cancellationToken);
        if (!TemperatureRules.IsAllowed(celsius, TemperatureRules.MaxCelsius))
        {
            throw new ValidationException(nameof(celsius), "This temperature is not allowed.");
        }

        await _link.SendAsync(agentId, new SetTemperatureRequest(printerId, sensorId, celsius), cancellationToken);
    }

    /// <param name="sensorId">The <see cref="TemperatureSensor.Id"/> of the nozzle shown to the user as active.</param>
    /// <param name="distanceMm">The length in millimetres; negative to retract. The agent checks the nozzle's temperature.</param>
    public async Task ExtrudeFilament(Guid userId, Guid printerId, string sensorId, int distanceMm, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.ControlPrint, cancellationToken);
        if (!ExtrusionRules.IsAllowed(distanceMm))
        {
            throw new ValidationException(nameof(distanceMm), "This length is not allowed.");
        }

        await _link.SendAsync(agentId, new ExtrudeFilamentRequest(printerId, sensorId, distanceMm), cancellationToken);
    }

    /// <param name="edit">What to set, and what the user saw in the slot. The agent checks the type and the slot.</param>
    public async Task EditFilament(Guid userId, Guid printerId, FilamentEdit edit, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.ControlPrint, cancellationToken);
        if (!PrinterActionRules.IsColor(edit.Color))
        {
            throw new ValidationException("color", "This is not a colour.");
        }

        await _link.SendAsync(agentId, new EditFilamentRequest(printerId, edit), cancellationToken);
    }

    public async Task PausePrint(Guid userId, Guid printerId, CancellationToken cancellationToken) =>
        await _link.SendAsync(await AgentOf(userId, printerId, Permission.ControlPrint, cancellationToken), new PausePrintRequest(printerId), cancellationToken);

    public async Task ResumePrint(Guid userId, Guid printerId, CancellationToken cancellationToken) =>
        await _link.SendAsync(await AgentOf(userId, printerId, Permission.ControlPrint, cancellationToken), new ResumePrintRequest(printerId), cancellationToken);

    /// <summary>
    /// Trusts what the printer identifies itself with now, such as a new certificate, so the agent signs in to it again.
    /// Whoever may do this decides which device gets the printer's saved access code.
    /// </summary>
    /// <param name="identity">The <see cref="PrinterCondition.IdentityToTrust"/> the user was shown.</param>
    /// <exception cref="ValidationException">The printer does not wait for this identity.</exception>
    /// <exception cref="NotFoundException">The printer is disabled or its agent does not run it.</exception>
    public async Task TrustIdentity(Guid userId, Guid printerId, string identity, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.ManagePrinters, cancellationToken);
        IdentityValidator.ValidateOrThrow(identity);
        await _link.SendAsync(agentId, new TrustPrinterIdentityRequest(printerId, identity), cancellationToken);
    }

    /// <summary>
    /// Runs one of the printer's actions. It needs the permission of the action's danger
    /// (<see cref="PrinterActionPermissions"/>), at least <see cref="Permission.ControlPrint"/>. The agent checks that
    /// against the action as it is when the run starts, together with its values and the printer's state.
    /// </summary>
    /// <exception cref="ForbiddenException">The user may not run the action.</exception>
    /// <exception cref="ValidationException">The values do not fit the action.</exception>
    /// <exception cref="ActionUnavailableException">The printer is not in one of the action's states.</exception>
    /// <exception cref="UnconfirmedCommandException">The printer did not say whether it took the action.</exception>
    /// <exception cref="NotFoundException">The printer is not connected, or has no such action.</exception>
    /// <exception cref="ActionChangedException">The reviewed action or target changed or cannot be verified.</exception>
    public async Task RunAction(Guid userId, Guid printerId, PrinterActionRun run, CancellationToken cancellationToken)
    {
        if (run is { Arguments.Count: <= PrinterActionRunValidator.MaxArguments })
        {
            run = run with { Arguments = new Dictionary<string, string>(run.Arguments, StringComparer.Ordinal) };
        }

        var access = await _routing.AccessTo(userId, printerId, PrinterActionPermissions.For(PrinterActionDanger.Low), cancellationToken);
        ActionRunValidator.ValidateOrThrow(run);
        if (run.ConfirmedRevision is not null && !PrinterActionRules.IsConfirmationRevision(run.ConfirmedRevision))
        {
            throw new ActionChangedException("Cannot verify this action. Refresh the list or update the app and agent.");
        }

        var userName = await _routing.UserNameOf(userId, cancellationToken);
        await _link.SendAsync(
            access.AgentId, new RunConfirmedPrinterActionRequest(printerId, run, MaxDangerOf(access.Permissions)) { RequestedBy = userName }, cancellationToken);
    }

    // The most dangerous action these permissions allow; the caller has already required the least.
    private static PrinterActionDanger MaxDangerOf(IReadOnlySet<Permission> permissions) =>
        Enum.GetValues<PrinterActionDanger>().Where(danger => permissions.Contains(PrinterActionPermissions.For(danger))).Max();

    public async Task SendConsoleCommand(Guid userId, Guid printerId, string command, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.SendCommands, cancellationToken);
        if (!ConsoleCommandRules.TryNormalize(command, out var normalized, out var error))
        {
            throw new ValidationException(nameof(command), error!);
        }

        await _link.SendAsync(agentId, new SendConsoleCommandRequest(printerId, normalized), cancellationToken);
    }

    /// <summary>
    /// What starting a file involves: its plates and the start options, which the user chooses from before the print
    /// starts. Null when the printer's connector offers no choices.
    /// </summary>
    public async Task<PrintStartPlan?> GetPrintStartPlan(Guid userId, Guid printerId, string fileName, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.ControlPrint, cancellationToken);
        FileNameValidator.ValidateOrThrow(fileName);
        return (await _link.SendAsync(agentId, new GetPrintStartPlanRequest(printerId, fileName), cancellationToken)).Plan;
    }

    /// <summary>
    /// Starts printing a file, with what the user chose from its start plan, or null for the defaults. The start is
    /// recorded for the print job it begins (<see cref="PrintStartRecords"/>).
    /// </summary>
    public async Task StartPrint(Guid userId, Guid printerId, string fileName, PrintStartChoices? choices, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.ControlPrint, cancellationToken);
        FileNameValidator.ValidateOrThrow(fileName);
        if (choices is not null)
        {
            StartChoicesValidator.ValidateOrThrow(choices);
        }

        var start = await _starts.RecordStartAsync(userId, printerId, fileName, choices, cancellationToken);
        try
        {
            await _link.SendAsync(agentId, new StartPrintRequest(printerId, fileName) { Choices = choices }, cancellationToken);
        }
        // A cancelled or unconfirmed send may already have reached the printer; a start that never began expires with its window.
        catch (Exception ex) when (start is not null && ex is not (OperationCanceledException or UnconfirmedCommandException))
        {
            await _starts.ForgetStartAsync(start);
            throw;
        }
    }

    public async Task StopPrint(Guid userId, Guid printerId, CancellationToken cancellationToken) =>
        await _link.SendAsync(await AgentOf(userId, printerId, Permission.ControlPrint, cancellationToken), new StopPrintRequest(printerId), cancellationToken);

    /// <summary>
    /// Tests connection settings. For a saved printer (<paramref name="printerId"/>) the secrets the user left
    /// untouched are filled in from the saved ones, and its own agent runs the test. A new printer, or a saved one
    /// without an agent, is tested by the agent it would be created with: <paramref name="agentId"/>, or else the
    /// only agent of <paramref name="workspaceId"/>. The user must be allowed to use that agent. A user who may not read
    /// the saved secrets must enter or remove each of them to test anything else than what is saved, or to test on an
    /// agent of another workspace.
    /// </summary>
    /// <exception cref="ValidationException">
    /// <paramref name="printerId"/> is given with another connector than the printer's: its saved secrets are not
    /// sent to a connector they were not entered for. Or a saved secret has to be entered again, or the connector id or
    /// the settings are not acceptable.
    /// </exception>
    public async Task<ConnectionTestResult> TestConnection(
        Guid userId,
        Guid workspaceId,
        string connectorId,
        IReadOnlyDictionary<string, string> settings,
        Guid? printerId,
        Guid? agentId,
        CancellationToken cancellationToken)
    {
        var test = new ConnectionTest(connectorId, settings);
        Guid? target = null;
        SavedPrinterSecrets? saved = null;
        var sameDestination = true;
        if (printerId is { } id)
        {
            // Authorizes the user before the saved secrets are read.
            target = await _routing.AssignedAgentOf(userId, id, Permission.ManagePrinters, cancellationToken);
            ConnectionTestValidator.ValidateOrThrow(test);
            saved = await _secrets.ReadSavedAsync(id, connectorId, cancellationToken);
            sameDestination = saved.AreForTest(settings);
        }

        if (target is null)
        {
            if (agentId is null)
            {
                await _access.Require(userId, workspaceId, Permission.ManagePrinters, cancellationToken);
            }

            var agent = await _routing.AgentForNewPrinter(workspaceId, agentId, cancellationToken)
                ?? throw new ValidationException(nameof(agentId), "Choose the agent that tests the connection.");
            await _access.Require(userId, agent.WorkspaceId, Permission.ManagePrinters, cancellationToken);
            ConnectionTestValidator.ValidateOrThrow(test);
            target = agent.Id;
            sameDestination &= saved is null || saved.WorkspaceId == agent.WorkspaceId;
        }

        if (saved is not null)
        {
            if (!sameDestination)
            {
                await saved.RequireMayRedirect(_access, userId, settings, cancellationToken);
            }

            settings = saved.With(settings).Values;
        }

        var request = new TestConnectionRequest(connectorId, settings) { PrinterId = printerId };
        return (await _link.SendAsync(target.Value, request, cancellationToken)).Result;
    }

    /// <summary>
    /// The printers found on the network of the agent a new printer would be created with: <paramref name="agentId"/>,
    /// or else the only agent of <paramref name="workspaceId"/>. The user must be allowed to add printers with it.
    /// </summary>
    public async Task<IReadOnlyList<DiscoveredPrinter>> DiscoverPrinters(
        Guid userId, Guid workspaceId, Guid? agentId, CancellationToken cancellationToken)
    {
        if (agentId is null)
        {
            await _access.Require(userId, workspaceId, Permission.ManagePrinters, cancellationToken);
        }

        var target = agentId
            ?? (await _routing.AgentForNewPrinter(workspaceId, requested: null, cancellationToken))?.Id
            ?? throw new ValidationException(nameof(agentId), "Choose the agent that looks for printers.");
        await _access.RequireForAgent(userId, target, Permission.ManagePrinters, cancellationToken);

        return (await _link.SendAsync(target, new DiscoverPrintersRequest(), cancellationToken)).Printers;
    }

    public async Task UploadFile(Guid userId, Guid printerId, Stream content, string fileName, bool overwrite, CancellationToken cancellationToken)
    {
        var agentId = await AgentOf(userId, printerId, Permission.ManageFiles, cancellationToken);
        UploadNameValidator.ValidateOrThrow(fileName);

        // The agent checks again when it stores the file. This one spares sending a file that will be refused.
        if (!overwrite && await FindFileAsync(agentId, printerId, fileName, cancellationToken) is { } existing)
        {
            throw FileExistsException.Named(existing.FileName);
        }

        var uploadId = await _link.UploadAsync(agentId, content, cancellationToken);
        try
        {
            await _link.SendAsync(agentId, new StorePrinterFileRequest(printerId, uploadId, fileName) { Overwrite = overwrite }, cancellationToken);
        }
        catch (Exception ex) when (ex is OperationCanceledException or AgentTimeoutException)
        {
            // The agent may not have taken the upload: do not leave it behind.
            await AgentLinkUploads.AbortQuietlyAsync(_link, agentId, uploadId);
            if (ex is AgentTimeoutException)
            {
                // The agent may still replace the file. No link to the library is better than a wrong one.
                await _starts.ForgetCopyAsync(printerId, fileName);
            }

            throw;
        }

        // The file under this name is no longer a library file sent earlier; a library send records its copy again.
        await _starts.ForgetCopyAsync(printerId, fileName);
    }

    /// <summary>
    /// The file on a printer that an upload under this name replaces; null when there is none. The caller has checked the user's
    /// permission and that <paramref name="agentId"/> runs the printer.
    /// </summary>
    internal async Task<PrintMetadata?> FindFileAsync(Guid agentId, Guid printerId, string fileName, CancellationToken cancellationToken) =>
        (await _link.SendAsync(agentId, new FindPrinterFileRequest(printerId, fileName), cancellationToken)).File;

    // Also the authorization: it fails unless the user has the permission in the printer's workspace.
    private Task<Guid> AgentOf(Guid userId, Guid printerId, Permission permission, CancellationToken cancellationToken) =>
        _routing.AgentOf(userId, printerId, permission, cancellationToken);
}
