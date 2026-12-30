using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Authorization;
using OctaGrid.Application.Secrets;
using OctaGrid.Application.Services;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Data.Sqlite;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Extensions;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Printers;
using OctaGrid.Testing;

namespace OctaGrid.Application.Tests;

/// <summary>
/// A real (in-memory) SQLite database with one user in one workspace that has one agent, and a link that records
/// what is sent instead of reaching an agent. For the services that talk to agents.
/// </summary>
internal sealed class AgentLinkFixture : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly AesGcmSecretProtector _protector = new(new FixedKeySource());

    public AgentLinkFixture()
    {
        Connectors = new AgentConnectors(Link);
        Connectors.Report(AgentId, Link.Connectors);
        _connection.Open();
        using var context = NewContext();
        context.Database.EnsureCreated();

        context.Users.Add(TestData.User(UserId, "Test", "test@example.com"));
        context.Workspaces.Add(TestData.Workspace(WorkspaceId, "Test workspace", UserId));
        context.Agents.Add(new Agent { Id = AgentId, Name = "Agent", WorkspaceId = WorkspaceId });
        context.SaveChanges();
    }

    public Guid AgentId { get; } = Guid.NewGuid();

    public RecordingAgentLink Link { get; } = new();

    /// <summary>What the backend knows of the agents' connectors: <see cref="AgentId"/> reported them when it connected.</summary>
    public AgentConnectors Connectors { get; private set; }

    public Guid UserId { get; } = Guid.NewGuid();

    public Guid WorkspaceId { get; } = Guid.NewGuid();

    /// <summary>Another member of the workspace, with the given role.</summary>
    public Guid AddMember(Role role)
    {
        using var context = NewContext();
        var user = TestData.User(Guid.NewGuid(), role.ToString(), $"{Guid.NewGuid():N}@example.com");
        context.Users.Add(user);
        context.SaveChanges();
        TestData.AddMember(context, WorkspaceId, user.Id, role);
        return user.Id;
    }

    /// <summary>As after a restart of the backend, before any agent reported its connectors.</summary>
    public void ForgetConnectors() => Connectors = new AgentConnectors(Link);

    /// <summary>Another agent in the test workspace.</summary>
    public Guid AddAgent()
    {
        using var context = NewContext();
        var agent = new Agent { Id = Guid.NewGuid(), Name = "Second agent", WorkspaceId = WorkspaceId };
        context.Agents.Add(agent);
        context.SaveChanges();
        return agent.Id;
    }

    /// <summary>An agent in a workspace the test user is not a member of.</summary>
    public Guid AddForeignAgent()
    {
        using var context = NewContext();
        var owner = TestData.User(Guid.NewGuid(), "Someone else", $"{Guid.NewGuid():N}@example.com");
        var workspace = TestData.Workspace(Guid.NewGuid(), "Someone else's", owner.Id);
        var agent = new Agent { Id = Guid.NewGuid(), Name = "Foreign", WorkspaceId = workspace.Id };
        context.Users.Add(owner);
        context.Workspaces.Add(workspace);
        context.Agents.Add(agent);
        context.SaveChanges();
        return agent.Id;
    }

    public async Task<PrinterResponse> CreatePrinter(bool enabled = true, Guid? agentId = null)
    {
        await using var context = NewContext();
        return await Printers(context).Create(
            UserId,
            WorkspaceId,
            new CreatePrinterRequest(
                "Printer",
                "octagrid.bambu-mqtt",
                new Dictionary<string, string> { ["url"] = "192.168.1.5" },
                new Dictionary<string, string> { ["apiKey"] = "123456" },
                enabled,
                agentId),
            CancellationToken.None);
    }

    public void Dispose() => _connection.Dispose();

    /// <param name="interceptor">Steps into the context's saves, to stage what another writer does meanwhile.</param>
    public OctaGridContext NewContext(IOutboxSignal? outboxSignal = null, TimeProvider? time = null, IInterceptor? interceptor = null)
    {
        var options = new DbContextOptionsBuilder<OctaGridContext>().UseOctaGridSqlite(_connection);
        if (interceptor is not null)
        {
            options.AddInterceptors(interceptor);
        }

        return new(options.Options, outboxSignal, time);
    }

    public PrintersService Printers(OctaGridContext context, TimeProvider? time = null) =>
        new(context, TestAccess.For(context), Routing(context), Secrets(context), Declared(context), time: time);

    public PrinterSecretStore Secrets(OctaGridContext context) => new(context, _protector);

    public PrinterProfileFilesService ProfileFiles(OctaGridContext context, TimeProvider? time = null) =>
        new(context, TestAccess.For(context), Routing(context), Secrets(context), Declared(context), Connectors, time: time);

    public PrinterActionSettingsService ActionSettings(OctaGridContext context, WorkspaceAccess? access = null, TimeProvider? time = null) =>
        new(context, access ?? TestAccess.For(context), Routing(context), Link, new AgentProfilesService(Profiles(context), Link, new AgentPushGate()), time);

    private DeclaredSecrets Declared(OctaGridContext context) => new(TestAccess.For(context), Connectors);

    public PrinterProfiles Profiles(OctaGridContext context) => new(context, Secrets(context));

    public static PrinterRouting Routing(OctaGridContext context) => new(context, TestAccess.For(context));

    /// <summary>Takes the printer away from its agent, as when the agent is removed.</summary>
    public void UnassignPrinter(Guid printerId)
    {
        using var context = NewContext();
        context.Printers.Single(p => p.Id == printerId).Unassign();
        context.SaveChanges();
    }

    private sealed class FixedKeySource : ISecretKeySource
    {
        public byte[] GetOrCreateKey() => Enumerable.Range(1, AesGcmSecretProtector.KeySize).Select(i => (byte)i).ToArray();
    }
}

/// <summary>
/// Records every request with the agent it was sent to, and answers with an empty success. Requests, replies, errors
/// and notifications cross JSON on the way, as they will over a network link.
/// </summary>
internal sealed class RecordingAgentLink : IAgentLink
{
    public List<(Guid AgentId, AgentRequest Request)> Sent { get; } = [];

    public Guid UploadId { get; } = Guid.NewGuid();

    /// <summary>Agents that are not connected: requests to them fail as the real link fails them.</summary>
    public HashSet<Guid> Unreachable { get; } = [];

    /// <summary>
    /// The pictures the agent answers <see cref="GetPrintThumbnailRequest"/> and <see cref="GetPrintJobPictureRequest"/>
    /// with, by file name.
    /// </summary>
    public Dictionary<string, PrintThumbnail> Thumbnails { get; } = [];

    /// <summary>
    /// When set, <see cref="GetPrintJobPictureRequest"/> answers only once this completes, whatever the cancellation
    /// token says: a connector stuck in a read it does not cancel.
    /// </summary>
    public Task? ThumbnailsHang { get; set; }

    /// <summary>When set, the printers' action lists are answered only once this completes; the read ignores its token.</summary>
    public Task? ActionListsHang { get; set; }

    /// <summary>When set, the agent confirms its printers only once this completes; the send ignores its token.</summary>
    public Task? ProfilesHang { get; set; }

    /// <summary>Agents that get every request but answer only once their task completes, or never when it is cancelled first.</summary>
    public Dictionary<Guid, Task> AnswersAfter { get; } = [];

    /// <summary>What the agent answers <see cref="GetPrintJobDetailsRequest"/> with, by file name; none for a file left out.</summary>
    public Dictionary<string, PrintJobDetails> JobDetails { get; } = [];

    /// <summary>Requests of this type are refused by the agent with a validation error, as an agent that rejects them.</summary>
    public Type? Refused { get; set; }

    /// <summary>Requests of this type find no running session for their printer, as the agent answers them then.</summary>
    public Type? WithoutSession { get; set; }

    /// <summary>Requests of this type reach the agent, but the wait for its reply is cancelled.</summary>
    public Type? CancelledAfterSending { get; set; }

    /// <summary>Requests of this type reach the agent, but it does not answer them before their deadline.</summary>
    public Type? TimedOut { get; set; }

    /// <summary>Requests of this type reach the agent, but the printer does not confirm that it took the command.</summary>
    public Type? Unconfirmed { get; set; }

    /// <summary>
    /// The content of the files the agent can download, by name. A download hands them out in pieces of
    /// <see cref="DownloadChunkSize"/> bytes; a file left out is not on the printer.
    /// </summary>
    public Dictionary<string, byte[]> Downloadable { get; } = [];

    public const int DownloadChunkSize = 4;

    private readonly Dictionary<Guid, byte[]> _downloads = [];

    /// <summary>The files the agent answers <see cref="ListPrinterFilesRequest"/> with.</summary>
    public List<PrintMetadata> Files { get; } = [];

    public Dictionary<Guid, PrinterActionsReply> ActionLists { get; } = [];

    public Task<TReply> SendAsync<TReply>(Guid agentId, AgentRequest<TReply> request, CancellationToken cancellationToken)
        where TReply : AgentReply
    {
        if (Unreachable.Contains(agentId))
        {
            throw AgentHandshake.Unavailable(agentId, AgentConnectionState.Offline);
        }

        var envelope = AgentWire.Cross(new AgentRequestEnvelope(agentId, Guid.NewGuid(), request));
        var received = (AgentRequest<TReply>)envelope.Request;

        if (received.GetType() == Refused)
        {
            var refusal = AgentError.From(new ValidationException("request", "The agent refused the request."));
            throw AgentWire.Cross(new AgentReplyEnvelope(envelope.CorrelationId, Reply: null, refusal)).Error!.ToException();
        }

        if (received is DownloadPrinterFileRequest { FileName: var wanted } && !Downloadable.ContainsKey(wanted))
        {
            var missing = AgentError.From(new NotFoundException($"'{wanted}' is not on the printer."));
            throw AgentWire.Cross(new AgentReplyEnvelope(envelope.CorrelationId, Reply: null, missing)).Error!.ToException();
        }

        if (received.GetType() == WithoutSession)
        {
            var missing = AgentError.From(new NotFoundException("The printer is not connected."));
            throw AgentWire.Cross(new AgentReplyEnvelope(envelope.CorrelationId, Reply: null, missing)).Error!.ToException();
        }

        lock (Sent)
        {
            Sent.Add((agentId, received));
        }

        if (received.GetType() == CancelledAfterSending)
        {
            throw new OperationCanceledException();
        }

        if (received.GetType() == TimedOut)
        {
            throw new AgentTimeoutException(agentId, "The agent did not answer in time.");
        }

        if (received.GetType() == Unconfirmed)
        {
            var unconfirmed = AgentError.From(new UnconfirmedCommandException("The printer did not answer."));
            throw AgentWire.Cross(new AgentReplyEnvelope(envelope.CorrelationId, Reply: null, unconfirmed)).Error!.ToException();
        }

        AgentReply reply = received switch
        {
            // Small pieces, so a short stream still arrives as several of them.
            BeginUploadRequest => new UploadStartedReply(UploadId, MaxChunkSize: 4),
            ListPrinterFilesRequest => new PrinterFilesReply(Files.ToList()),
            FindPrinterFileRequest r => new PrinterFileReply(Files.FirstOrDefault(f => f.FileName == r.FileName)),
            DownloadPrinterFileRequest r => StartDownload(Downloadable[r.FileName]),
            DownloadChunkRequest r => new DownloadChunkReply(_downloads[r.DownloadId].Skip(r.Sequence * DownloadChunkSize).Take(DownloadChunkSize).ToArray()),
            GetPrinterFileDetailsRequest => new PrinterFilesReply([]),
            GetPrintStartPlanRequest => new PrintStartPlanReply(null),
            GetPrinterActionsRequest r => ActionLists.GetValueOrDefault(r.PrinterId) ?? new PrinterActionsReply([]),
            GetPrintThumbnailRequest r => new PrintThumbnailReply(Thumbnails.GetValueOrDefault(r.FileName)),
            GetPrintJobPictureRequest r => new PrintThumbnailReply(Thumbnails.GetValueOrDefault(r.FileName)),
            GetPrintJobDetailsRequest r => new PrintJobDetailsReply(JobDetails.GetValueOrDefault(r.FileName)),
            GetPrinterCameraRequest => new PrinterCameraReply(new PrinterCamera { Rotation = 90 }),
            GetCameraFrameRequest r => new CameraFrameReply((r.SeenSequence ?? 0) + 1, [(byte)((r.SeenSequence ?? 0) + 1)]),
            GetPrinterConsoleRequest => new PrinterConsoleReply(new ConsolePage([], 0, false, Guid.Empty)),
            GetPrinterEventsRequest => new PrinterEventsReply(new PrinterEventPage([], 0, false, Guid.Empty)),
            GetConnectorsRequest => new ConnectorsReply(Connectors.ToList()),
            DiscoverPrintersRequest => new DiscoveredPrintersReply([]),
            GetExtensionsRequest => new ExtensionsReply([]),
            GetDeveloperFolderRequest => new DeveloperFolderReply(null),
            // Each printer as running, so a test can tell an answer from the agent apart from the offline fallback.
            GetPrinterBackfillRequest r => new PrinterBackfillReply(r.Printers
                .Select(p => new PrinterBackfill(
                    p.PrinterId,
                    new PrinterTelemetry(p.PrinterId) { State = UniversalPrinterState.Idle },
                    []))
                .ToList()),
            TestConnectionRequest => new ConnectionTestReply(Extensions.Models.ConnectionTestResult.Ok()),
            AgentRequest<ExtensionChangeReply> => new ExtensionChangeReply(ExtensionInstallResult.Ok(null, "Done")),
            AgentRequest<AgentAck> => new AgentAck(),
            _ => throw new NotSupportedException($"The recording link has no answer for {request.GetType().Name}."),
        };

        var answer = (TReply)AgentWire.Cross(new AgentReplyEnvelope(envelope.CorrelationId, reply)).Reply!;
        if (AnswersAfter.TryGetValue(agentId, out var ready))
        {
            return AnswerOnce(ready);
        }

        return (received, ThumbnailsHang, ActionListsHang, ProfilesHang) switch
        {
            (GetPrintJobPictureRequest, { } hang, _, _) => hang.ContinueWith(_ => answer, TaskScheduler.Default),
            (GetPrinterActionsRequest, _, { } hang, _) => hang.ContinueWith(_ => answer, TaskScheduler.Default),
            (ApplyPrinterProfilesRequest, _, _, { } hang) => hang.ContinueWith(_ => answer, TaskScheduler.Default),
            _ => Task.FromResult(answer),
        };

        async Task<TReply> AnswerOnce(Task answers)
        {
            await answers.WaitAsync(cancellationToken);
            return answer;
        }
    }

    private DownloadStartedReply StartDownload(byte[] content)
    {
        var id = Guid.NewGuid();
        _downloads[id] = content;
        return new DownloadStartedReply(id, content.Length);
    }

    private readonly AgentNotificationFanOut _fanOut = new();

    /// <summary>The connectors every agent answers <see cref="GetConnectorsRequest"/> with.</summary>
    public List<ConnectorDescriptor> Connectors { get; } = [];

    public AgentConnectionState GetConnectionState(Guid agentId) =>
        Unreachable.Contains(agentId) ? AgentConnectionState.Offline : AgentConnectionState.Online;

    public AgentNotificationSubscription Subscribe(AgentNotificationChannel channel) => _fanOut.Subscribe(channel);

    /// <summary>Reports a notification from an agent to whoever listens, as the real link does.</summary>
    public void Notify(Guid agentId, AgentNotification notification)
    {
        _fanOut.Publish(AgentWire.Cross(new AgentNotificationEnvelope(agentId, notification)));
    }
}
