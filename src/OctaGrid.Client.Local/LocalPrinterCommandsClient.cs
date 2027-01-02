using System.Runtime.CompilerServices;
using OctaGrid.Application.Services;
using OctaGrid.Client.Contracts;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Messaging;

using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Local;

/// <summary>
/// What the UI asks of printers, handed to <see cref="PrinterCommandsService"/> as the local user. The service
/// authorizes the call and sends it to the printer's agent, the way a server does.
/// </summary>
internal sealed class LocalPrinterCommandsClient : IPrinterCommandsClient
{
    private readonly LocalCalls _calls;

    public LocalPrinterCommandsClient(LocalCalls calls)
    {
        _calls = calls;
    }

    public Task<IReadOnlyList<ConnectorDescriptor>> GetConnectorsAsync(Guid agentId, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService, IReadOnlyList<ConnectorDescriptor>>((printers, userId) => printers.GetConnectors(userId, agentId, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<AgentConnectorsResponse>> GetWorkspaceConnectorsAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService, IReadOnlyList<AgentConnectorsResponse>>((printers, userId) => printers.GetWorkspaceConnectors(userId, workspaceId, cancellationToken), cancellationToken);

    public Task DeleteFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService>((printers, userId) => printers.DeleteFile(userId, printerId, fileName, cancellationToken), cancellationToken);

    public Task<Stream> OpenFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService, Stream>((printers, userId) => printers.OpenFile(userId, printerId, fileName, cancellationToken), cancellationToken);

    public Task<PrinterCamera?> GetCameraAsync(Guid printerId, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService, PrinterCamera?>((printers, userId) => printers.GetCamera(userId, printerId, cancellationToken), cancellationToken);

    public async IAsyncEnumerable<byte[]> WatchCameraAsync(Guid printerId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var pictures = await _calls.Run<PrinterCommandsService, IAsyncEnumerable<byte[]>>(
            (printers, userId) => printers.WatchCamera(userId, printerId, cancellationToken), cancellationToken);
        await foreach (var picture in pictures.ConfigureAwait(false))
        {
            yield return picture;
        }
    }

    public Task<ConsolePage> GetPrinterConsoleAsync(Guid printerId, long? afterSequence, int limit, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService, ConsolePage>((printers, userId) => printers.GetConsole(userId, printerId, afterSequence, limit, cancellationToken), cancellationToken);

    public Task<PrinterEventPage> GetPrinterEventsAsync(Guid printerId, long? afterSequence, int limit, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService, PrinterEventPage>((printers, userId) => printers.GetEvents(userId, printerId, afterSequence, limit, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<PrintMetadata>> GetPrinterFilesAsync(Guid printerId, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService, IReadOnlyList<PrintMetadata>>((printers, userId) => printers.GetFiles(userId, printerId, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<PrintMetadata>> GetPrinterFileDetailsAsync(Guid printerId, IReadOnlyList<string> fileNames, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService, IReadOnlyList<PrintMetadata>>((printers, userId) => printers.GetFileDetails(userId, printerId, fileNames, cancellationToken), cancellationToken);

    public Task<PrintThumbnail?> GetThumbnailAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService, PrintThumbnail?>((printers, userId) => printers.GetThumbnail(userId, printerId, fileName, cancellationToken), cancellationToken);

    public Task HomePrinterAsync(Guid printerId, CancellationToken cancellationToken) =>
        _calls.CommandPrinter(printerId, (printers, userId, token) => printers.HomePrinter(userId, printerId, token), cancellationToken);

    public Task MovePrinterAsync(Guid printerId, MotionAxis axis, double distanceMm, CancellationToken cancellationToken) =>
        _calls.CommandPrinter(printerId, (printers, userId, token) => printers.MovePrinter(userId, printerId, axis, distanceMm, token), cancellationToken);

    public Task SetTemperatureAsync(Guid printerId, string sensorId, int celsius, CancellationToken cancellationToken) =>
        _calls.CommandPrinter(printerId, (printers, userId, token) => printers.SetTemperature(userId, printerId, sensorId, celsius, token), cancellationToken);

    public Task ExtrudeFilamentAsync(Guid printerId, string sensorId, int distanceMm, CancellationToken cancellationToken) =>
        _calls.CommandPrinter(printerId, (printers, userId, token) => printers.ExtrudeFilament(userId, printerId, sensorId, distanceMm, token), cancellationToken);

    public Task EditFilamentAsync(Guid printerId, FilamentEdit edit, CancellationToken cancellationToken) =>
        _calls.CommandPrinter(printerId, (printers, userId, token) => printers.EditFilament(userId, printerId, edit, token), cancellationToken);

    public Task PausePrintJobAsync(Guid printerId, CancellationToken cancellationToken) =>
        _calls.CommandPrinter(printerId, (printers, userId, token) => printers.PausePrint(userId, printerId, token), cancellationToken);

    public Task TrustPrinterIdentityAsync(Guid printerId, string identity, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService>((printers, userId) => printers.TrustIdentity(userId, printerId, identity, cancellationToken), cancellationToken);

    public Task ResumePrintJobAsync(Guid printerId, CancellationToken cancellationToken) =>
        _calls.CommandPrinter(printerId, (printers, userId, token) => printers.ResumePrint(userId, printerId, token), cancellationToken);

    public Task SendConsoleCommandAsync(Guid printerId, string command, CancellationToken cancellationToken) =>
        _calls.CommandPrinter(printerId, (printers, userId, token) => printers.SendConsoleCommand(userId, printerId, command, token), cancellationToken);

    public Task<OfferedPrinterActions> GetPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken) =>
        _calls.Run<PrinterActionSettingsService, OfferedPrinterActions>((actions, userId) => actions.Offered(userId, printerId, cancellationToken), cancellationToken);

    public Task<PrinterActionPreferences> GetPrinterActionPreferencesAsync(Guid printerId, CancellationToken cancellationToken) =>
        _calls.Run<PrinterActionSettingsService, PrinterActionPreferences>((actions, userId) => actions.Preferences(userId, printerId, cancellationToken), cancellationToken);

    public Task RunPrinterActionAsync(Guid printerId, PrinterActionRun run, CancellationToken cancellationToken) =>
        _calls.CommandPrinter(printerId, (printers, userId, token) => printers.RunAction(userId, printerId, run, token), cancellationToken);

    public Task<IReadOnlyList<UserPrinterAction>> GetUserPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken) =>
        _calls.Run<PrinterActionSettingsService, IReadOnlyList<UserPrinterAction>>((actions, userId) => actions.List(userId, printerId, cancellationToken), cancellationToken);

    public Task<UserPrinterAction> SaveUserPrinterActionAsync(Guid printerId, UserPrinterAction action, CancellationToken cancellationToken) =>
        _calls.Run<PrinterActionSettingsService, UserPrinterAction>((actions, userId) => actions.Save(userId, printerId, action, cancellationToken), cancellationToken);

    public Task DeleteUserPrinterActionAsync(Guid printerId, Guid actionId, CancellationToken cancellationToken) =>
        _calls.Run<PrinterActionSettingsService>((actions, userId) => actions.Delete(userId, printerId, actionId, cancellationToken), cancellationToken);

    public Task SetPrinterActionHiddenAsync(Guid printerId, string actionId, bool hidden, CancellationToken cancellationToken) =>
        _calls.Run<PrinterActionSettingsService>((actions, userId) => actions.SetHidden(userId, printerId, actionId, hidden, cancellationToken), cancellationToken);

    public Task SetPinnedPrinterActionsAsync(Guid printerId, PrinterActionPins pins, CancellationToken cancellationToken) =>
        _calls.Run<PrinterActionSettingsService>((actions, userId) => actions.SetPinned(userId, printerId, pins, cancellationToken), cancellationToken);

    public Task SavePrinterActionOverrideAsync(Guid printerId, PrinterActionOverride change, CancellationToken cancellationToken) =>
        _calls.Run<PrinterActionSettingsService>((actions, userId) => actions.SaveOverride(userId, printerId, change, cancellationToken), cancellationToken);

    public Task ResetPrinterActionOverrideAsync(Guid printerId, string actionId, CancellationToken cancellationToken) =>
        _calls.Run<PrinterActionSettingsService>((actions, userId) => actions.ResetOverride(userId, printerId, actionId, cancellationToken), cancellationToken);

    public Task SetPrinterActionOrderAsync(Guid printerId, IReadOnlyList<string> actionIds, CancellationToken cancellationToken) =>
        _calls.Run<PrinterActionSettingsService>((actions, userId) => actions.SetOrder(userId, printerId, actionIds, cancellationToken), cancellationToken);

    public Task<MissingPrinterActions> GetMissingPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken) =>
        _calls.Run<PrinterActionSettingsService, MissingPrinterActions>((actions, userId) => actions.Missing(userId, printerId, cancellationToken), cancellationToken);

    public Task ClearMissingPrinterActionsAsync(Guid printerId, IReadOnlyList<string> actionIds, long printerVersion, CancellationToken cancellationToken) =>
        _calls.SaveOffCallerThread<PrinterActionSettingsService>((actions, userId) => actions.ClearMissing(userId, printerId, actionIds, printerVersion, cancellationToken), cancellationToken);

    public Task<PrintStartPlan?> GetPrintStartPlanAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService, PrintStartPlan?>((printers, userId) => printers.GetPrintStartPlan(userId, printerId, fileName, cancellationToken), cancellationToken);

    public Task StartPrintJobAsync(Guid printerId, string fileName, PrintStartChoices? choices, CancellationToken cancellationToken) =>
        _calls.CommandPrinter(printerId, (printers, userId, token) => printers.StartPrint(userId, printerId, fileName, choices, token), cancellationToken);

    public Task StopPrintJobAsync(Guid printerId, CancellationToken cancellationToken) =>
        _calls.CommandPrinter(printerId, (printers, userId, token) => printers.StopPrint(userId, printerId, token), cancellationToken);

    public Task<ConnectionTestResult> TestConnectionAsync(
        Guid workspaceId,
        string connectorId,
        IReadOnlyDictionary<string, string> settings,
        Guid? printerId,
        Guid? agentId,
        CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService, ConnectionTestResult>(
            (printers, userId) => printers.TestConnection(userId, workspaceId, connectorId, settings, printerId, agentId, cancellationToken),
            cancellationToken);

    public Task<IReadOnlyList<DiscoveredPrinter>> DiscoverPrintersAsync(Guid workspaceId, Guid? agentId, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService, IReadOnlyList<DiscoveredPrinter>>(
            (printers, userId) => printers.DiscoverPrinters(userId, workspaceId, agentId, cancellationToken),
            cancellationToken);

    public Task UploadFileAsync(Guid printerId, Stream stream, string fileName, bool overwrite, CancellationToken cancellationToken) =>
        _calls.Run<PrinterCommandsService>((printers, userId) => printers.UploadFile(userId, printerId, stream, fileName, overwrite, cancellationToken), cancellationToken);
}
