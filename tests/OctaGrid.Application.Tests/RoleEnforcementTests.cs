using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Authorization;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Services;
using OctaGrid.Application.Telemetry;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Library;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Places;
using OctaGrid.Protocol.Printers;
using OctaGrid.Protocol.PrintHistory;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Application.Tests;

/// <summary>
/// Every action a user can ask for, with the permission it needs. Each is tried as every role: it is forbidden
/// exactly when the role lacks the permission, and then nothing reaches an agent. A new service method belongs
/// in <see cref="Actions"/>.
/// </summary>
public sealed class RoleEnforcementTests : IDisposable
{
    private const string Connector = "octagrid.bambu-mqtt";

    // The address the fixture's printer is saved with: another one also needs its secret again (SavedSecretDestinationTests).
    private static readonly IReadOnlyDictionary<string, string> Url = new Dictionary<string, string> { ["url"] = "192.168.1.5" };
    private static readonly IReadOnlyDictionary<string, string> NoSecrets = new Dictionary<string, string>();
    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();
    private static readonly UserPrinterAction Home = new(Guid.Empty, "Home", "G28", PrinterActionDanger.Medium, [UniversalPrinterState.Idle]);

    private static readonly byte[] ProfileFile = JsonSerializer.SerializeToUtf8Bytes(
        new PrinterProfilesFile(PrinterProfilesFile.FormatName, PrinterProfilesFile.CurrentVersion, DateTimeOffset.UnixEpoch, [new PrinterProfileEntry("Imported", Connector, Url)]),
        ProtocolJson.Options);

    private static readonly Dictionary<string, (Permission Needs, Func<Scene, Guid, Task> Run)> Actions = new()
    {
        ["printers.get"] = (Permission.View, (s, u) => s.Printers.GetPrinter(u, s.WorkspaceId, s.PrinterId, None)),
        ["printers.list"] = (Permission.View, (s, u) => s.Printers.GetPrintersList(u, s.WorkspaceId, new GetPrintersQuery(null), None)),
        ["printers.create"] = (Permission.ManagePrinters, (s, u) => s.Printers.Create(u, s.WorkspaceId, new CreatePrinterRequest("New", Connector, Url, NoSecrets), None)),
        ["printers.update"] = (Permission.ManagePrinters, (s, u) => s.Printers.Update(u, s.PrinterId, new UpdatePrinterRequest("Renamed", Connector, Url, null, s.PrinterVersion), None)),
        ["printers.rename"] = (Permission.ManagePrinters, (s, u) => s.Printers.UpdateIdentity(u, s.PrinterId, new UpdatePrinterIdentityRequest("Renamed"), None)),
        ["printers.enable"] = (Permission.ManagePrinters, (s, u) => s.Printers.SetEnabled(u, s.PrinterId, false, None)),
        ["printers.delete"] = (Permission.ManagePrinters, (s, u) => s.Printers.Delete(u, s.PrinterId, None)),
        ["printers.export"] = (Permission.ManagePrinters, (s, u) => s.ProfileFiles.Export(u, s.WorkspaceId, new ExportPrinterProfilesRequest([s.PrinterId]), Stream.Null, None)),
        ["printers.export-secrets"] = (Permission.ExportPrinterSecrets, (s, u) => s.ProfileFiles.Export(u, s.WorkspaceId, new ExportPrinterProfilesRequest([s.PrinterId], IncludeSecrets: true), Stream.Null, None)),
        ["printers.export-actions"] = (Permission.SendCommands, (s, u) => s.ProfileFiles.Export(u, s.WorkspaceId, new ExportPrinterProfilesRequest([s.PrinterId], IncludeActions: true), Stream.Null, None)),
        ["printers.import-read"] = (Permission.ManagePrinters, (s, u) => s.ProfileFiles.ReadFile(u, s.WorkspaceId, new MemoryStream(ProfileFile), None)),
        ["printers.import"] = (Permission.ManagePrinters, (s, u) => s.ProfileFiles.Import(u, s.WorkspaceId, new ImportPrinterProfilesRequest([new PrinterProfileEntry("Imported", Connector, NoSecrets)]), None)),
        ["printers.import-actions"] = (Permission.SendCommands, (s, u) => s.ProfileFiles.Import(u, s.WorkspaceId, new ImportPrinterProfilesRequest([new PrinterProfileEntry("Imported", Connector, NoSecrets, Actions: [Home])]), None)),

        ["print.start"] = (Permission.ControlPrint, (s, u) => s.Commands.StartPrint(u, s.PrinterId, "a.gcode", null, None)),
        ["print.plan"] = (Permission.ControlPrint, (s, u) => s.Commands.GetPrintStartPlan(u, s.PrinterId, "a.gcode", None)),
        ["motion.home"] = (Permission.ControlPrint, (s, u) => s.Commands.HomePrinter(u, s.PrinterId, None)),
        ["motion.move"] = (Permission.ControlPrint, (s, u) => s.Commands.MovePrinter(u, s.PrinterId, MotionAxis.X, 1, None)),
        ["temperature.set"] = (Permission.ControlPrint, (s, u) => s.Commands.SetTemperature(u, s.PrinterId, "nozzle", 60, None)),
        ["filament.edit"] = (Permission.ControlPrint, (s, u) => s.Commands.EditFilament(u, s.PrinterId, new FilamentEdit("ams:0", "PLA", "FFFFFF", null, null), None)),
        ["filament.extrude"] = (Permission.ControlPrint, (s, u) => s.Commands.ExtrudeFilament(u, s.PrinterId, "nozzle", 10, None)),
        ["print.pause"] = (Permission.ControlPrint, (s, u) => s.Commands.PausePrint(u, s.PrinterId, None)),
        ["print.resume"] = (Permission.ControlPrint, (s, u) => s.Commands.ResumePrint(u, s.PrinterId, None)),
        ["printers.trust-identity"] = (Permission.ManagePrinters, (s, u) => s.Commands.TrustIdentity(u, s.PrinterId, "AB12", None)),
        ["print.stop"] = (Permission.ControlPrint, (s, u) => s.Commands.StopPrint(u, s.PrinterId, None)),
        ["files.list"] = (Permission.View, (s, u) => s.Commands.GetFiles(u, s.PrinterId, None)),
        ["files.details"] = (Permission.View, (s, u) => s.Commands.GetFileDetails(u, s.PrinterId, ["a.gcode.3mf"], None)),
        ["files.thumbnail"] = (Permission.View, (s, u) => s.Commands.GetThumbnail(u, s.PrinterId, "a.gcode", None)),
        ["files.upload"] = (Permission.ManageFiles, (s, u) => s.Commands.UploadFile(u, s.PrinterId, new MemoryStream([1, 2, 3]), "a.gcode", overwrite: true, None)),
        ["files.delete"] = (Permission.ManageFiles, (s, u) => s.Commands.DeleteFile(u, s.PrinterId, "a.gcode", None)),
        ["files.download"] = (Permission.ManageFiles, async (s, u) => await (await s.Commands.OpenFile(u, s.PrinterId, "a.gcode", None)).DisposeAsync()),
        ["camera.get"] = (Permission.View, (s, u) => s.Commands.GetCamera(u, s.PrinterId, None)),
        ["camera.watch"] = (Permission.View, (s, u) => s.Commands.WatchCamera(u, s.PrinterId, None)),
        ["actions.list"] = (Permission.View, (s, u) => s.UserActions.Offered(u, s.PrinterId, None)),
        ["actions.run"] = (Permission.ControlPrint, (s, u) => s.Commands.RunAction(u, s.PrinterId, new PrinterActionRun("light", Empty, On: true), None)),
        ["user-actions.list"] = (Permission.SendCommands, (s, u) => s.UserActions.List(u, s.PrinterId, None)),
        ["user-actions.save"] = (Permission.SendCommands, (s, u) => s.UserActions.Save(u, s.PrinterId, Home, None)),
        ["user-actions.delete"] = (Permission.SendCommands, async (s, u) =>
            await s.UserActions.Delete(u, s.PrinterId, (await s.UserActions.Save(u, s.PrinterId, Home, None)).Id, None)),
        ["action-preferences.list"] = (Permission.View, (s, u) => s.UserActions.Preferences(u, s.PrinterId, None)),
        ["action-visibility.set"] = (Permission.ManagePrinters, (s, u) => s.UserActions.SetHidden(u, s.PrinterId, "light", true, None)),
        ["action-pins.set"] = (Permission.ManagePrinters, (s, u) => s.UserActions.SetPinned(u, s.PrinterId, new PrinterActionPins { PrinterVersion = s.PrinterVersion, Pinned = ["light"] }, None)),
        ["action-overrides.save"] = (Permission.SendCommands, (s, u) =>
            s.UserActions.SaveOverride(u, s.PrinterId, new PrinterActionOverride("light") { Danger = PrinterActionDanger.Low }, None)),
        ["action-overrides.reset"] = (Permission.SendCommands, (s, u) => s.UserActions.ResetOverride(u, s.PrinterId, "light", None)),
        ["action-order.set"] = (Permission.ManagePrinters, (s, u) => s.UserActions.SetOrder(u, s.PrinterId, ["light"], None)),
        ["missing-actions.list"] = (Permission.ManagePrinters, (s, u) => s.UserActions.Missing(u, s.PrinterId, None)),
        ["missing-actions.clear"] = (Permission.ManagePrinters, (s, u) => s.UserActions.ClearMissing(u, s.PrinterId, ["macro:OLD"], s.PrinterVersion, None)),
        ["console.read"] = (Permission.View, (s, u) => s.Commands.GetConsole(u, s.PrinterId, null, 100, None)),
        ["console.send"] = (Permission.SendCommands, (s, u) => s.Commands.SendConsoleCommand(u, s.PrinterId, "M105", None)),
        ["events.read"] = (Permission.View, (s, u) => s.Commands.GetEvents(u, s.PrinterId, null, 100, None)),
        ["telemetry.watch"] = (Permission.View, (s, u) => s.Watch.Watch(u, Guid.NewGuid(), [s.PrinterId], [s.PrinterId], null, None)),
        ["connection.test-saved"] = (Permission.ManagePrinters, (s, u) => s.Commands.TestConnection(u, s.WorkspaceId, Connector, Url, s.PrinterId, null, None)),
        ["connection.test-new"] = (Permission.ManagePrinters, (s, u) => s.Commands.TestConnection(u, s.WorkspaceId, Connector, Url, null, s.AgentId, None)),
        ["connection.test-new-default-agent"] = (Permission.ManagePrinters, (s, u) => s.Commands.TestConnection(u, s.WorkspaceId, Connector, Url, null, null, None)),
        ["connectors.list"] = (Permission.View, (s, u) => s.Commands.GetConnectors(u, s.AgentId, None)),
        ["connectors.list-workspace"] = (Permission.View, (s, u) => s.Commands.GetWorkspaceConnectors(u, s.WorkspaceId, None)),
        ["printers.discover"] = (Permission.ManagePrinters, (s, u) => s.Commands.DiscoverPrinters(u, s.WorkspaceId, s.AgentId, None)),
        ["printers.discover-default-agent"] = (Permission.ManagePrinters, (s, u) => s.Commands.DiscoverPrinters(u, s.WorkspaceId, null, None)),

        ["history.list"] = (Permission.View, (s, u) => s.History.GetHistory(u, s.WorkspaceId, new GetPrintHistoryQuery(), None)),
        ["history.statistics"] = (Permission.View, (s, u) => s.History.GetStatistics(u, s.WorkspaceId, new GetPrintStatisticsQuery(), None)),
        ["history.picture"] = (Permission.View, (s, u) => s.History.GetPicture(u, s.PictureId, None)),
        ["history.repeat-plan"] = (Permission.ControlPrint, (s, u) => s.History.GetRepeatPlan(u, s.JobId, None)),
        ["history.delete"] = (Permission.ManagePrintHistory, (s, u) => s.History.DeleteJobs(u, s.WorkspaceId, new DeletePrintJobsRequest([s.JobId]), None)),
        ["history.clear"] = (Permission.ManagePrintHistory, (s, u) => s.History.ClearHistory(u, s.WorkspaceId, None)),

        ["places.list"] = (Permission.View, (s, u) => s.Places.GetList(u, s.WorkspaceId, None)),
        ["places.create"] = (Permission.ManagePrinters, (s, u) => s.Places.Create(u, s.WorkspaceId, new CreatePlaceRequest("New", [1]), None)),
        ["places.update"] = (Permission.ManagePrinters, (s, u) =>
            s.Places.Update(u, s.Place.Id, new UpdatePlaceRequest("Renamed", [new PlaceRowRequest(s.Place.Rows[0].Id, 2)], s.Place.Version), None)),
        ["places.delete"] = (Permission.ManagePrinters, (s, u) => s.Places.Delete(u, s.Place.Id, None)),
        ["places.place-printer"] = (Permission.ManagePrinters, (s, u) =>
            s.Places.PlacePrinter(u, s.PrinterId, new PlacePrinterRequest(s.Place.Id, s.Place.Rows[0].Id, 2, null), None)),
        ["places.unplace-printer"] = (Permission.ManagePrinters, (s, u) => s.Places.UnplacePrinter(u, s.PrinterId, None)),

        ["agents.list"] = (Permission.View, (s, u) => s.Agents.GetList(u, s.WorkspaceId, None)),
        ["agents.create"] = (Permission.ManageAgents, (s, u) => s.Agents.Create(u, s.WorkspaceId, new CreateAgentRequest("New"), None)),
        ["agents.update"] = (Permission.ManageAgents, (s, u) => s.Agents.Update(u, s.AgentId, new UpdateAgentRequest("Renamed"), None)),
        ["agents.assign-printer"] = (Permission.ManagePrinters, (s, u) => s.Agents.AssignPrinter(u, s.AgentId, s.PrinterId, None)),

        ["extensions.list"] = (Permission.View, (s, u) => s.Extensions.GetList(u, s.AgentId, None)),
        ["extensions.dev-folder.get"] = (Permission.View, (s, u) => s.Extensions.GetDeveloperFolder(u, s.AgentId, None)),
        ["extensions.set-enabled"] = (Permission.ManageExtensions, (s, u) => s.Extensions.SetEnabled(u, s.AgentId, "acme.printer", false, None)),
        ["extensions.install"] = (Permission.ManageExtensions, (s, u) => s.Extensions.Install(u, s.AgentId, new MemoryStream([1, 2, 3]), None)),
        ["extensions.approve"] = (Permission.ManageExtensions, (s, u) => s.Extensions.Approve(u, s.AgentId, "acme.printer", None)),
        ["extensions.uninstall"] = (Permission.ManageExtensions, (s, u) => s.Extensions.Uninstall(u, s.AgentId, "acme.printer", None)),
        ["extensions.dev-folder.set"] = (Permission.ManageExtensions, (s, u) => s.Extensions.SetDeveloperFolder(u, s.AgentId, "C:/dev", None)),
        ["extensions.dev-folder.reload"] = (Permission.ManageExtensions, (s, u) => s.Extensions.ReloadDeveloperExtensions(u, s.AgentId, None)),

        ["library.get"] = (Permission.ManageFiles, (s, u) => s.Library.GetLibrary(u, s.WorkspaceId, None)),
        ["library.file.add"] = (Permission.ManageFiles, (s, u) => s.Library.AddFile(u, s.Files.FolderId, new MemoryStream("G28"u8.ToArray()), "new.gcode", None)),
        ["library.file.rename"] = (Permission.ManageFiles, (s, u) => s.Library.RenameFile(u, s.Files.File.Id, "renamed.gcode", s.Files.File.Version, None)),
        ["library.file.move"] = (Permission.ManageFiles, (s, u) => s.Library.MoveFile(u, s.Files.File.Id, s.Files.FolderId, s.Files.File.Version, None)),
        ["library.file.delete"] = (Permission.ManageFiles, (s, u) => s.Library.DeleteFile(u, s.Files.File.Id, None)),
        ["library.file.send"] = (Permission.ManageFiles, (s, u) => s.Library.Send(u, s.Files.File.Id, s.PrinterId, overwrite: true, None)),
        ["library.file.open"] = (Permission.ManageFiles, async (s, u) => await (await s.Library.OpenFile(u, s.Files.File.Id, None)).DisposeAsync()),
        ["library.file.thumbnail"] = (Permission.ManageFiles, (s, u) => s.Library.GetThumbnail(u, s.Files.File.Id, None)),
        ["library.folder.create"] = (Permission.ManageFiles, (s, u) => s.Library.CreateFolder(u, s.Files.FolderId, "New", None)),
        ["library.folder.rename"] = (Permission.ManageFiles, (s, u) => s.Library.RenameFolder(u, s.Files.FolderId, "Renamed", None)),
        ["library.folder.move"] = (Permission.ManageFiles, (s, u) => s.Library.MoveFolder(u, s.Files.OtherFolderId, s.Files.FolderId, None)),
        ["library.folder.delete"] = (Permission.ManageFiles, (s, u) => s.Library.DeleteFolder(u, s.Files.FolderId, None)),

        ["workspace.update"] = (Permission.ManageWorkspace, (s, u) => s.Workspaces.Update(u, s.WorkspaceId, new UpdateWorkspaceRequest("Renamed"), None)),
    };

    private readonly AgentLinkFixture _fixture = new();
    private readonly TempLibraryFolder _library = new();
    private readonly TempPictureFolder _pictures = new();
    private readonly RolePermissionPolicy _policy = new();

    private static CancellationToken None => CancellationToken.None;

    public static TheoryData<Role, string> Cases()
    {
        var cases = new TheoryData<Role, string>();
        foreach (var role in Enum.GetValues<Role>())
        {
            foreach (var action in Actions.Keys)
            {
                cases.Add(role, action);
            }
        }

        return cases;
    }

    public void Dispose()
    {
        _fixture.Dispose();
        _library.Dispose();
        _pictures.Dispose();
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task An_action_is_forbidden_exactly_when_the_role_lacks_its_permission(Role role, string action)
    {
        var (needs, run) = Actions[action];
        var printer = await _fixture.CreatePrinter();
        var place = await AddPlace(printer.Id);

        var files = await AddLibraryContent();
        var pictureId = await AddPicture();
        var jobId = await AddJob(printer.Id);
        var userId = _fixture.AddMember(role);

        // The printer's connector takes G-code, so that sending the library's file is allowed to succeed.
        _fixture.Link.Connectors.Add(new ConnectorDescriptor(Connector, "Printer", "1.0.0", "Acme", ConnectorCapabilities.Files, []) { UploadExtensions = [".gcode"] });
        _fixture.Link.Downloadable["a.gcode"] = [1, 2, 3];

        await using (var setup = _fixture.NewContext())
        {
            var saved = await setup.Printers.SingleAsync(p => p.Id == printer.Id, None);
            saved.SetActionHidden("macro:OLD", true);
            saved.ObserveOfferedActions([]);
            await setup.SaveChangesAsync(None);
        }

        // Clearing what is saved about missing actions needs a complete list.
        _fixture.Link.ActionLists[printer.Id] = new PrinterActionsReply([]) { IsComplete = true };

        await using var context = _fixture.NewContext();
        var access = TestAccess.For(context);
        var commands = new PrinterCommandsService(access, new PrinterRouting(context, access), _fixture.Secrets(context), _fixture.Link, _fixture.Connectors, new PrintStartRecords(context));
        var thrown = await Record.ExceptionAsync(() => run(new Scene(_fixture, context, printer.Id, place, _library.Service(context, printers: commands), files, _pictures.Store, pictureId, jobId), userId));

        if (_policy.For(role).Contains(needs))
        {
            Assert.Null(thrown);
        }
        else
        {
            Assert.IsType<ForbiddenException>(thrown);
            Assert.Empty(_fixture.Link.Sent);
        }
    }

    // A place with the printer in the first of two positions.
    private async Task<PlaceResponse> AddPlace(Guid printerId)
    {
        await using var context = _fixture.NewContext();
        var places = new PlacesService(context, TestAccess.For(context));
        var place = await places.Create(_fixture.UserId, _fixture.WorkspaceId, new CreatePlaceRequest("Bench", [2]), None);
        await places.PlacePrinter(_fixture.UserId, printerId, new PlacePrinterRequest(place.Id, place.Rows[0].Id, 1, null), None);
        return (await places.GetList(_fixture.UserId, _fixture.WorkspaceId, None)).Single();
    }

    // A picture of a print in the workspace, with its image stored.
    private async Task<Guid> AddPicture()
    {
        var encoded = PrintPictureEncoder.Encode(TempPictureFolder.Png(64, 64))!;
        var picture = PrintPicture.Create(Guid.NewGuid(), _fixture.WorkspaceId, new string('a', PrintPicture.Sha256Length), EncodedPicture.ContentType, encoded.Width, encoded.Height, encoded.Data.Length, DateTimeOffset.UtcNow);
        await _pictures.Store.SaveAsync(picture.WorkspaceId, picture.Id, encoded.Data, None);
        await using var context = _fixture.NewContext();
        context.PrintPictures.Add(picture);
        await context.SaveChangesAsync(None);
        return picture.Id;
    }

    // A print the printer finished.
    private async Task<Guid> AddJob(Guid printerId)
    {
        var job = PrintJob.Start(_fixture.WorkspaceId, printerId, "Printer", "a.gcode", DateTimeOffset.UtcNow);
        job.Finish(PrintJobOutcome.Completed, DateTimeOffset.UtcNow);
        await using var context = _fixture.NewContext();
        context.PrintJobs.Add(job);
        await context.SaveChangesAsync(None);
        return job.Id;
    }

    // A folder with nothing in it, another, and a file at the top.
    private async Task<LibraryContent> AddLibraryContent()
    {
        await using var context = _fixture.NewContext();
        var library = _library.Service(context);
        var root = (await library.GetLibrary(_fixture.UserId, _fixture.WorkspaceId, None)).RootFolderId;
        var folder = await library.CreateFolder(_fixture.UserId, root, "Folder", None);
        var other = await library.CreateFolder(_fixture.UserId, root, "Other", None);
        var file = await library.AddFile(_fixture.UserId, root, new MemoryStream("G28"u8.ToArray()), "a.gcode", None);
        return new LibraryContent(folder.Id, other.Id, file);
    }

    private sealed record LibraryContent(Guid FolderId, Guid OtherFolderId, LibraryFileResponse File);

    /// <summary>The services over one context, and the things in the workspace an action can be tried on.</summary>
    private sealed class Scene
    {
        public Scene(
            AgentLinkFixture fixture,
            OctaGridContext context,
            Guid printerId,
            PlaceResponse place,
            LibraryService library,
            LibraryContent files,
            IPrintPictureStore pictures,
            Guid pictureId,
            Guid jobId)
        {
            Library = library;
            Files = files;
            var access = TestAccess.For(context);
            WorkspaceId = fixture.WorkspaceId;
            AgentId = fixture.AgentId;
            PrinterId = printerId;
            PrinterVersion = context.Printers.Where(p => p.Id == printerId).Select(p => p.Version).Single();
            Place = place;
            Printers = fixture.Printers(context);
            ProfileFiles = fixture.ProfileFiles(context);
            var routing = new PrinterRouting(context, access);
            Commands = new PrinterCommandsService(access, routing, fixture.Secrets(context), fixture.Link, fixture.Connectors, new PrintStartRecords(context));
            UserActions = fixture.ActionSettings(context, access);
            Watch = new PrinterWatchService(routing, fixture.Link, new PrinterWatchRegistry());
            Extensions = new ExtensionsService(access, fixture.Link);
            Places = new PlacesService(context, access);
            Agents = new AgentsService(context, access, fixture.Link);
            Workspaces = new WorkspacesService(context, access);
            History = new PrintHistoryService(context, access, pictures, Commands);
            PictureId = pictureId;
            JobId = jobId;
        }

        public PrintHistoryService History { get; }

        public Guid PictureId { get; }

        public Guid JobId { get; }

        public Guid AgentId { get; }

        public long PrinterVersion { get; }

        public LibraryService Library { get; }

        public LibraryContent Files { get; }

        public AgentsService Agents { get; }

        public PrinterCommandsService Commands { get; }

        public PrinterActionSettingsService UserActions { get; }

        public PlaceResponse Place { get; }

        public PlacesService Places { get; }

        public ExtensionsService Extensions { get; }

        public Guid PrinterId { get; }

        public PrintersService Printers { get; }

        public PrinterProfileFilesService ProfileFiles { get; }

        public PrinterWatchService Watch { get; }

        public Guid WorkspaceId { get; }

        public WorkspacesService Workspaces { get; }
    }
}
