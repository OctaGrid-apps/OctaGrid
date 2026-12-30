using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OctaGrid.Agent.Core.Connectors;
using OctaGrid.Agent.Core.Extensions;
using OctaGrid.Agent.Core.Link;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Notifications;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Printers;
using OctaGrid.Testing;

namespace OctaGrid.Agent.Core.Tests;

/// <summary>
/// The agent's side of the link: a request message in, the worker does it, a reply or an error out. Every message
/// crosses JSON on the way, as it will over a network link.
/// </summary>
public sealed class AgentRequestDispatcherTests : IAsyncDisposable
{
    private static readonly Guid AgentId = Guid.NewGuid();

    private readonly FakeConnector _connector;
    private readonly string _connectorData = Path.Combine(Path.GetTempPath(), "octagrid-tests", "dispatcher-connectors", Guid.NewGuid().ToString("N"));
    private readonly AgentRequestDispatcher _dispatcher;
    private readonly AgentDownloads _downloads;
    private readonly string _downloadFolder = Path.Combine(Path.GetTempPath(), "octagrid-tests", "dispatcher-downloads", Guid.NewGuid().ToString("N"));
    private readonly string _extensionsFolder = Path.Combine(Path.GetTempPath(), "octagrid-tests", "dispatcher-extensions", Guid.NewGuid().ToString("N"));
    private readonly AgentNotificationHub _hub = new();
    private readonly List<AgentNotification> _notifications = [];
    private readonly PrinterProfile _printer = new(Guid.NewGuid(), "acme.fake", new Dictionary<string, string> { ["url"] = "10.0.0.1" });
    private readonly List<StoringSession> _sessions = [];
    private readonly string _uploadFolder = Path.Combine(Path.GetTempPath(), "octagrid-tests", "dispatcher", Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _time = new();
    private readonly AgentUploads _uploads;
    private readonly AgentWorker _worker;
    private bool _sessionsFail;

    public AgentRequestDispatcherTests()
    {
        _connector = new FakeConnector("acme.fake", _ =>
        {
            if (_sessionsFail)
            {
                throw new InvalidOperationException("The connector cannot create a session.");
            }

            var session = new StoringSession();
            _sessions.Add(session);
            return session;
        });
        _worker = new AgentWorker(
            new ExtensionManager(new ConnectorRegistry().Add(_connector), new InMemoryStateStore(), extensionsRoot: _extensionsFolder),
            connectorDataRoot: _connectorData,
            timeProvider: _time);
        _uploads = new AgentUploads(_uploadFolder);
        _downloads = new AgentDownloads(_downloadFolder);
        _dispatcher = new AgentRequestDispatcher(_worker, _uploads, _downloads, _hub, time: _time);
        _hub.Published += n =>
        {
            lock (_notifications)
            {
                _notifications.Add(n);
            }
        };
    }

    public async ValueTask DisposeAsync()
    {
        // Every notification crosses JSON, also those the test did not look at.
        _ = Notified<AgentNotification>();
        _dispatcher.Dispose();
        _uploads.Dispose();
        _downloads.Dispose();
        await _worker.DisposeAsync();
        foreach (var folder in new[] { _uploadFolder, _downloadFolder, _extensionsFolder, _connectorData })
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    /// <summary>A session that keeps what is uploaded to it and can be told to refuse commands.</summary>
    private sealed class StoringSession : IPrinterSession, IPrintControl, IFileStorage, IFileDetails, IFileDownload, IThumbnails, IConsoleInput, IVerifiedPrinterActions, IPrinterIdentityTrust, ICameraSource
    {
        public CameraFeedTests.FakeCamera CameraSource { get; } = new();

        public Task<PrinterCamera?> GetCameraAsync(CancellationToken cancellationToken) => CameraSource.GetCameraAsync(cancellationToken);

        public IAsyncEnumerable<byte[]> StreamCameraAsync(CancellationToken cancellationToken) => CameraSource.StreamCameraAsync(cancellationToken);

        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<string> Calls { get; } = [];

        public Task Started => _started.Task;

        public ITelemetrySink? Telemetry { get; private set; }

        public Dictionary<string, byte[]> Stored { get; } = [];

        public async Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken)
        {
            Telemetry = telemetry;
            _started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ConnectionTestResult.Fail("No route to host"));

        public Task StartPrintAsync(string fileName, CancellationToken cancellationToken) => Record($"start:{fileName}");

        /// <summary>When set, a pause waits for this and ends early when it is cancelled.</summary>
        public Task? PauseWaits { get; set; }

        /// <summary>When set, runs when a waiting pause is cancelled, as a connector's own callback would.</summary>
        public Action? PauseCancelled { get; set; }

        public async Task PausePrintAsync(CancellationToken cancellationToken)
        {
            await Record("pause");
            var waiting = (PauseWaits ?? Task.CompletedTask).WaitAsync(cancellationToken);

            // The last callback registered runs first, so this one runs before the wait ends and removes it.
            await using var cancelled = cancellationToken.Register(() => PauseCancelled?.Invoke());
            await waiting;
        }

        public Task ResumePrintAsync(CancellationToken cancellationToken) => Record("resume");

        public Task StopPrintAsync(CancellationToken cancellationToken) => Record("stop");

        public Task TrustIdentityAsync(string identity, CancellationToken cancellationToken) => Record($"trust:{identity}");

        public Task<IReadOnlyList<PrintMetadata>> ListFilesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PrintMetadata>>([new PrintMetadata("a.gcode", 10, null, null, null)]);

        public Task<IReadOnlyList<PrintMetadata>> GetFileDetailsAsync(IReadOnlyList<string> fileNames, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PrintMetadata>>(fileNames.Select(n => new PrintMetadata(n, 10, "PLA", 0.4, 60)).ToList());

        public Task<PrintThumbnail?> GetThumbnailAsync(string fileName, CancellationToken cancellationToken) =>
            Task.FromResult(fileName == "a.gcode" ? new PrintThumbnail("image/png", [1, 2, 3]) : null);

        public async Task UploadFileAsync(Stream content, string fileName, CancellationToken cancellationToken)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, cancellationToken);
            Stored[fileName] = copy.ToArray();
        }

        public Task DeleteFileAsync(string fileName, CancellationToken cancellationToken) => Record($"delete:{fileName}");

        public async Task DownloadFileAsync(string fileName, Stream destination, CancellationToken cancellationToken)
        {
            if (!Stored.TryGetValue(fileName, out var content))
            {
                throw new NotFoundException($"'{fileName}' is not on the printer.");
            }

            await destination.WriteAsync(content, cancellationToken);
        }

        public event EventHandler? ActionsChanged;

        public void RaiseActionsChanged() => ActionsChanged?.Invoke(this, EventArgs.Empty);

        public bool IsActionListComplete { get; set; } = true;

        public Task RunVerifiedActionAsync(PrinterActionDescriptor expected, PrinterActionRun run, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<PrinterActionDescriptor>> GetActionsAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Actions);

        public IReadOnlyList<PrinterActionDescriptor> Actions { get; set; } = [];

        public Task RunActionAsync(PrinterActionRun run, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>The printer takes commands without confirming them.</summary>
        public bool IsSilent { get; set; }

        public bool LostReply { get; set; }

        public Func<string, CancellationToken, Task> PrepareActionLineSender() => SendActionLineAsync;

        private Task SendActionLineAsync(string command, CancellationToken cancellationToken)
        {
            if (LostReply)
            {
                Calls.Add($"command:{command}");
                throw new UnconfirmedCommandException("The connection closed after submission.");
            }

            return SendCommandAsync(command, cancellationToken);
        }

        /// <summary>Runs while a command waits for its answer.</summary>
        public Func<Task> WhileWaiting { get; set; } = () => Task.CompletedTask;

        // G-code is taken; anything else is refused, as a printer refuses a command it does not know.
        public async Task SendCommandAsync(string command, CancellationToken cancellationToken)
        {
            if (LostReply)
            {
                throw new ValidationException("command", "Connection closed.");
            }

            await WhileWaiting();
            if (IsSilent)
            {
                throw new UnconfirmedCommandException("The printer did not answer.");
            }

            if (!command.StartsWith('G') && !command.StartsWith('M'))
            {
                throw new ValidationException("command", $"Unknown command \"{command}\".");
            }

            await Record($"command:{command}");
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private Task Record(string call)
        {
            Calls.Add(call);
            return Task.CompletedTask;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<AgentReplyEnvelope> Send(AgentRequest request, Guid? correlationId = null)
    {
        var envelope = AgentWire.Cross(new AgentRequestEnvelope(AgentId, correlationId ?? Guid.NewGuid(), request));
        return AgentWire.Cross(await _dispatcher.DispatchAsync(envelope, Ct));
    }

    private async Task<TReply> Ask<TReply>(AgentRequest<TReply> request)
        where TReply : AgentReply
    {
        var answer = await Send(request);
        Assert.True(answer.Succeeded, answer.Error?.Detail);
        return Assert.IsType<TReply>(answer.Reply);
    }

    private async Task<StoringSession> StartPrinterAsync()
    {
        await Ask(new ApplyPrinterProfilesRequest([_printer]));
        var session = Assert.Single(_sessions);
        await session.Started;
        return session;
    }

    private List<T> Notified<T>()
    {
        lock (_notifications)
        {
            // Crossed here, not when published: the hub logs and drops a subscriber's exception, so the test would not see it.
            return _notifications
                .Select(n => AgentWire.Cross(new AgentNotificationEnvelope(AgentId, n)).Notification)
                .OfType<T>()
                .ToList();
        }
    }

    private static readonly UserPrinterAction Preheat =
        new(Guid.NewGuid(), "Preheat", "M140 S{bed}\nM190 S{bed}", PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
        {
            Parameters = [new SettingField("bed", "Bed", SettingFieldType.Number) { Minimum = 0, Maximum = 110 }],
        };

    private async Task<StoringSession> StartPrinterWithUserActionAsync(UniversalPrinterState state = UniversalPrinterState.Idle)
    {
        await Ask(new ApplyPrinterProfilesRequest([_printer])
        {
            ActionSettings = new Dictionary<Guid, PrinterActionSettings> { [_printer.PrinterId] = new() { UserActions = [Preheat] } },
        });
        var session = Assert.Single(_sessions);
        await session.Started;
        session.Telemetry!.Send(new PrinterTelemetry(_printer.PrinterId) { State = state });
        return session;
    }

    [Fact]
    public async Task A_camera_is_described_and_sends_its_pictures_with_a_number_to_ask_for_the_next()
    {
        var session = await StartPrinterAsync();

        Assert.Equal(new PrinterCamera { Rotation = 90 }, (await Ask(new GetPrinterCameraRequest(_printer.PrinterId))).Camera);
        Assert.Equal(0, session.CameraSource.Connections);
        var first = Ask(new GetCameraFrameRequest(_printer.PrinterId, null));
        var stream = await session.CameraSource.OpenedAsync();
        stream.Send(CameraFeedTests.Jpeg(1));
        var seen = await first;
        stream.Send(CameraFeedTests.Jpeg(2));

        Assert.Equal(CameraFeedTests.Jpeg(1), seen.Jpeg);
        Assert.Equal(CameraFeedTests.Jpeg(2), (await Ask(new GetCameraFrameRequest(_printer.PrinterId, seen.Sequence))).Jpeg);

        await Ask(new ApplyPrinterProfilesRequest([]));
        await stream.Closed.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        var gone = await Send(new GetCameraFrameRequest(_printer.PrinterId, seen.Sequence));
        Assert.Equal(NotFoundException.Uri, gone.Error?.TypeUri);
    }

    [Fact]
    public async Task A_cancelled_request_stops_on_the_agent_and_others_go_on()
    {
        var session = await StartPrinterAsync();
        var printerAnswers = new TaskCompletionSource();
        session.PauseWaits = printerAnswers.Task;
        var cancelled = Guid.NewGuid();
        var pause = Send(new PausePrintRequest(_printer.PrinterId), cancelled);
        var other = Send(new PausePrintRequest(_printer.PrinterId));

        await Ask(new CancelRequest(cancelled));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pause.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.False(other.IsCompleted);
        printerAnswers.SetResult();
        Assert.True((await other).Succeeded);
    }

    [Fact]
    public async Task A_connector_that_fails_while_its_request_is_cancelled_does_not_fail_the_cancellation()
    {
        var session = await StartPrinterAsync();
        session.PauseWaits = new TaskCompletionSource().Task;
        session.PauseCancelled = () => throw new InvalidOperationException("The connector's own.");
        var cancelled = Guid.NewGuid();
        var pause = Send(new PausePrintRequest(_printer.PrinterId), cancelled);

        await Ask(new CancelRequest(cancelled));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pause.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }

    [Fact]
    public async Task A_connector_that_hangs_while_its_request_is_cancelled_does_not_hold_up_the_cancellation()
    {
        using var released = new ManualResetEventSlim();
        var session = await StartPrinterAsync();
        session.PauseWaits = new TaskCompletionSource().Task;
        session.PauseCancelled = () => released.Wait(CancellationToken.None);
        var cancelled = Guid.NewGuid();
        var pause = Send(new PausePrintRequest(_printer.PrinterId), cancelled);

        try
        {
            await Ask(new CancelRequest(cancelled)).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        }
        finally
        {
            released.Set();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pause.WaitAsync(TimeSpan.FromSeconds(30), Ct));
    }

    [Fact]
    public async Task Cancelling_a_request_that_was_already_answered_or_is_not_known_does_nothing()
    {
        await StartPrinterAsync();
        var answered = Guid.NewGuid();
        await Send(new PausePrintRequest(_printer.PrinterId), answered);

        await Ask(new CancelRequest(answered));
        await Ask(new CancelRequest(Guid.NewGuid()));
    }

    [Theory]
    [InlineData(UniversalPrinterState.Idle, true, true)]
    [InlineData(UniversalPrinterState.Idle, false, false)]
    [InlineData(UniversalPrinterState.Offline, true, false)]
    [InlineData(UniversalPrinterState.Connecting, true, false)]
    public async Task Only_an_online_printer_with_successful_discovery_reports_a_complete_inventory(
        UniversalPrinterState state, bool discovered, bool expected)
    {
        var session = await StartPrinterWithUserActionAsync(state);
        session.IsActionListComplete = discovered;
        session.RaiseActionsChanged();

        var reply = await Ask(new GetPrinterActionsRequest(_printer.PrinterId));

        Assert.Equal(expected, reply.IsComplete);
        Assert.Equal(UserPrinterActionRules.ActionIdOf(Preheat.Id), Assert.Single(reply.Actions).Id);
    }

    private async Task<RunConfirmedPrinterActionRequest> RunPreheatAsync(string bed, PrinterActionDanger maxDanger = PrinterActionDanger.Medium)
    {
        var offered = Assert.Single((await Ask(new GetPrinterActionsRequest(_printer.PrinterId))).Actions);
        var run = new PrinterActionRun(offered.Id, new Dictionary<string, string> { ["bed"] = bed })
        {
            ConfirmedRevision = offered.ConfirmationRevision,
        };
        return new RunConfirmedPrinterActionRequest(_printer.PrinterId, run, maxDanger)
        {
            RequestedBy = "Ada",
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_edit_before_or_during_a_run_never_sends_another_line(bool afterFirstCommand)
    {
        var session = await StartPrinterWithUserActionAsync();
        var request = await RunPreheatAsync("70");
        Task EditAsync() => Ask(new ApplyPrinterProfilesRequest([_printer])
        {
            ActionSettings = new Dictionary<Guid, PrinterActionSettings>
            {
                [_printer.PrinterId] = new() { UserActions = [Preheat with { Gcode = "M140 S{bed}\nG28" }] },
            },
        });
        if (afterFirstCommand)
        {
            session.WhileWaiting = EditAsync;
        }
        else
        {
            await EditAsync();
        }

        var answer = await Send(request);

        Assert.Equal(afterFirstCommand ? UnconfirmedCommandException.Uri : ActionChangedException.Uri, answer.Error?.TypeUri);
        Assert.Equal<string>(afterFirstCommand ? ["command:M140 S70"] : [], session.Calls);
    }

    [Fact]
    public async Task An_action_stops_between_lines_when_the_printer_leaves_its_allowed_states()
    {
        var session = await StartPrinterWithUserActionAsync();
        session.WhileWaiting = () =>
        {
            session.Telemetry!.Send(new PrinterTelemetry(_printer.PrinterId) { State = UniversalPrinterState.Printing });
            return Task.CompletedTask;
        };

        var answer = await Send(await RunPreheatAsync("70"));

        Assert.Equal(UnconfirmedCommandException.Uri, answer.Error?.TypeUri);
        Assert.Equal(["command:M140 S70"], session.Calls);
    }

    [Fact]
    public async Task A_run_without_a_confirmed_revision_is_refused()
    {
        var session = await StartPrinterWithUserActionAsync();
        var run = new PrinterActionRun(UserPrinterActionRules.ActionIdOf(Preheat.Id), new Dictionary<string, string> { ["bed"] = "70" });

        var answer = await Send(new RunConfirmedPrinterActionRequest(_printer.PrinterId, run, PrinterActionDanger.High));

        Assert.Equal(ActionChangedException.Uri, answer.Error?.TypeUri);
        Assert.Empty(session.Calls);
    }

    [Fact]
    public async Task A_users_action_is_offered_and_runs_as_its_filled_in_G_code_recorded_with_who_ran_it()
    {
        var session = await StartPrinterWithUserActionAsync();

        var offered = Assert.Single((await Ask(new GetPrinterActionsRequest(_printer.PrinterId))).Actions);
        await Ask(await RunPreheatAsync("70"));

        Assert.Equal((UserPrinterActionRules.ActionIdOf(Preheat.Id), PrinterActionSource.UserDefined), (offered.Id, offered.Source));
        Assert.Equal(["command:M140 S70", "command:M190 S70"], session.Calls);
        var events = (await Ask(new GetPrinterEventsRequest(_printer.PrinterId, null, 100))).Page.Events;
        Assert.Contains(events, e => e is { Code: "action.run", Message: "Ada ran Preheat." });
    }

    [Fact]
    public async Task An_unrelated_connector_notification_does_not_interrupt_a_users_action()
    {
        var session = await StartPrinterWithUserActionAsync();
        session.WhileWaiting = () =>
        {
            if (session.Calls.Count == 0)
            {
                session.RaiseActionsChanged();
            }

            return Task.CompletedTask;
        };

        await Ask(await RunPreheatAsync("70"));

        Assert.Equal(["command:M140 S70", "command:M190 S70"], session.Calls);
    }

    [Fact]
    public async Task A_lost_reply_to_the_first_action_line_records_uncertainty_and_stops_the_run()
    {
        var session = await StartPrinterWithUserActionAsync();
        session.LostReply = true;

        var answer = await Send(await RunPreheatAsync("70"));

        Assert.Equal(UnconfirmedCommandException.Uri, answer.Error?.TypeUri);
        Assert.Equal(["command:M140 S70"], session.Calls);
        var events = (await Ask(new GetPrinterEventsRequest(_printer.PrinterId, null, 100))).Page.Events;
        Assert.Contains(events, e => e is { Code: "action.run", Message: "Ada ran Preheat, but the printer did not confirm it." });
    }

    [Fact]
    public async Task A_run_the_printer_did_not_confirm_fails_and_is_still_recorded()
    {
        var session = await StartPrinterWithUserActionAsync();
        session.IsSilent = true;

        var answer = await Send(await RunPreheatAsync("70"));

        Assert.Equal(UnconfirmedCommandException.Uri, answer.Error?.TypeUri);
        var events = (await Ask(new GetPrinterEventsRequest(_printer.PrinterId, null, 100))).Page.Events;
        Assert.Contains(events, e => e is { Code: "action.run", Message: "Ada ran Preheat, but the printer did not confirm it." });
    }

    [Fact]
    public async Task An_unconfirmed_run_is_recorded_under_the_name_it_was_sent_with()
    {
        var session = await StartPrinterWithUserActionAsync();
        session.IsSilent = true;
        session.WhileWaiting = () => Ask(new ApplyPrinterProfilesRequest([_printer])
        {
            ActionSettings = new Dictionary<Guid, PrinterActionSettings>
            {
                [_printer.PrinterId] = new() { UserActions = [Preheat with { Name = "Park" }] },
            },
        });

        await Send(await RunPreheatAsync("70"));

        var events = (await Ask(new GetPrinterEventsRequest(_printer.PrinterId, null, 100))).Page.Events;
        Assert.Contains(events, e => e is { Code: "action.run", Message: "Ada ran Preheat, but the printer did not confirm it." });
    }

    [Fact]
    public async Task Clients_are_told_each_time_a_connector_says_its_actions_changed()
    {
        var session = await StartPrinterAsync();

        session.RaiseActionsChanged();
        session.RaiseActionsChanged();

        Assert.Equal([_printer.PrinterId, _printer.PrinterId], Notified<PrinterActionsChanged>().Select(c => c.PrinterId));
    }

    [Theory]
    [InlineData("120", PrinterActionDanger.Medium, UniversalPrinterState.Idle, ValidationException.Uri)]
    [InlineData("70", PrinterActionDanger.Low, UniversalPrinterState.Idle, ForbiddenException.Uri)]
    [InlineData("70", PrinterActionDanger.High, UniversalPrinterState.Printing, ActionUnavailableException.Uri)]
    public async Task A_users_action_that_does_not_fit_sends_nothing(string bed, PrinterActionDanger maxDanger, UniversalPrinterState state, string error)
    {
        var session = await StartPrinterWithUserActionAsync(state);

        var answer = await Send(await RunPreheatAsync(bed, maxDanger));

        Assert.Equal(error, answer.Error?.TypeUri);
        Assert.Empty(session.Calls);
    }

    [Fact]
    public void The_hello_names_the_agent_and_the_protocol_it_was_built_with()
    {
        var agentId = Guid.NewGuid();

        var hello = AgentRequestDispatcher.Hello(agentId);

        Assert.Equal(agentId, hello.AgentId);
        Assert.Equal(AgentProtocol.Version, hello.ProtocolVersion);
        Assert.False(string.IsNullOrWhiteSpace(hello.AgentVersion));
    }

    [Fact]
    public async Task The_reply_carries_the_correlation_id_of_the_request()
    {
        var correlationId = Guid.NewGuid();

        var answer = await Send(new GetConnectorsRequest(), correlationId);

        Assert.Equal(correlationId, answer.CorrelationId);
    }

    [Fact]
    public async Task Applying_profiles_starts_the_printers()
    {
        await StartPrinterAsync();

        Assert.Equal(_printer.PrinterId, Assert.Single(_connector.Created).PrinterId);
    }

    [Fact]
    public async Task Print_commands_reach_the_printer_session()
    {
        var session = await StartPrinterAsync();

        await Ask(new StartPrintRequest(_printer.PrinterId, "benchy.gcode"));
        await Ask(new PausePrintRequest(_printer.PrinterId));
        await Ask(new ResumePrintRequest(_printer.PrinterId));
        await Ask(new StopPrintRequest(_printer.PrinterId));
        await Ask(new DeletePrinterFileRequest(_printer.PrinterId, "old.gcode"));

        Assert.Equal(["start:benchy.gcode", "pause", "resume", "stop", "delete:old.gcode"], session.Calls);
    }

    [Fact]
    public async Task Trusting_an_identity_reaches_the_printer_session()
    {
        var session = await StartPrinterAsync();

        await Ask(new TrustPrinterIdentityRequest(_printer.PrinterId, "AB12"));

        Assert.Equal(["trust:AB12"], session.Calls);
    }

    [Fact]
    public async Task Queries_answer_with_what_the_worker_knows()
    {
        await StartPrinterAsync();

        var files = await Ask(new ListPrinterFilesRequest(_printer.PrinterId));
        var connectors = await Ask(new GetConnectorsRequest());
        var extensions = await Ask(new GetExtensionsRequest());
        var events = await Ask(new GetPrinterEventsRequest(_printer.PrinterId, null, 10));
        var console = await Ask(new GetPrinterConsoleRequest(_printer.PrinterId, null, 10));
        var folder = await Ask(new GetDeveloperFolderRequest());

        Assert.Equal("a.gcode", Assert.Single(files.Files).FileName);
        Assert.Equal("acme.fake", Assert.Single(connectors.Connectors).Id);
        Assert.Equal(1, Assert.Single(extensions.Extensions).ActivePrinters);
        Assert.NotNull(events.Page);
        Assert.NotNull(console.Page);
        Assert.Null(folder.Folder);
    }

    [Fact]
    public async Task File_details_are_read_by_the_printers_connector()
    {
        await StartPrinterAsync();

        var details = await Ask(new GetPrinterFileDetailsRequest(_printer.PrinterId, ["a.gcode", "b.gcode"]));

        Assert.Equal(["a.gcode", "b.gcode"], details.Files.Select(f => f.FileName));
        Assert.All(details.Files, f => Assert.Equal("PLA", f.MaterialType));
    }

    [Fact]
    public async Task A_thumbnail_is_read_by_the_printers_connector()
    {
        await StartPrinterAsync();

        var found = await Ask(new GetPrintThumbnailRequest(_printer.PrinterId, "a.gcode"));
        var missing = await Ask(new GetPrintThumbnailRequest(_printer.PrinterId, "b.gcode"));

        Assert.Equal([1, 2, 3], found.Thumbnail!.Data);
        Assert.Null(missing.Thumbnail);
    }

    [Fact]
    public async Task File_details_of_an_unknown_printer_are_none()
    {
        var details = await Ask(new GetPrinterFileDetailsRequest(Guid.NewGuid(), ["a.gcode"]));

        Assert.Empty(details.Files);
    }

    [Fact]
    public async Task A_connection_test_returns_the_connectors_verdict()
    {
        var reply = await Ask(new TestConnectionRequest("acme.fake", new Dictionary<string, string> { ["url"] = "10.0.0.1" }));

        Assert.False(reply.Result.Success);
        Assert.Equal("No route to host", reply.Result.Error);
    }

    [Fact]
    public async Task A_connection_test_of_a_saved_printer_gets_that_printers_connector_data()
    {
        await StartPrinterAsync();

        await Ask(new TestConnectionRequest(_printer.ConnectorId, _printer.Settings) { PrinterId = _printer.PrinterId });

        Assert.Equal(2, _connector.Contexts.Count);
        Assert.Equal(_connector.Contexts[0].DataDirectory, _connector.Contexts[1].DataDirectory);
    }

    [Fact]
    public async Task A_file_uploaded_in_pieces_is_stored_on_the_printer_and_the_temporary_file_is_removed()
    {
        var session = await StartPrinterAsync();
        var content = Enumerable.Range(0, 150_000).Select(i => (byte)i).ToArray();

        var started = await Ask(new BeginUploadRequest(content.Length));
        var sequence = 0;
        foreach (var piece in content.Chunk(started.MaxChunkSize))
        {
            await Ask(new UploadChunkRequest(started.UploadId, sequence++, piece));
        }

        await Ask(new StorePrinterFileRequest(_printer.PrinterId, started.UploadId, "part.gcode"));

        Assert.True(sequence > 1);
        Assert.Equal(content, session.Stored["part.gcode"]);
        Assert.Empty(Directory.GetFiles(_uploadFolder));
    }

    [Fact]
    public async Task An_uploaded_extension_package_is_installed_and_the_temporary_file_is_removed()
    {
        const string manifest = """
            {
              "id": "acme.uploaded",
              "name": "Uploaded",
              "version": "1.0.0",
              "publisher": "Acme",
              "kind": "connector",
              "host": ">=1.0.0 <2.0.0",
              "assembly": "Acme.dll",
              "entryType": "Acme.Connector"
            }
            """;
        using var package = new MemoryStream();
        using (var zip = new ZipArchive(package, ZipArchiveMode.Create, leaveOpen: true))
        await using (var entry = zip.CreateEntry(ExtensionManifest.FileName).Open())
        {
            await entry.WriteAsync(Encoding.UTF8.GetBytes(manifest), TestContext.Current.CancellationToken);
        }

        var started = await Ask(new BeginUploadRequest(package.Length));
        await Ask(new UploadChunkRequest(started.UploadId, 0, package.ToArray()));
        var reply = await Ask(new InstallExtensionRequest(started.UploadId));

        Assert.True(reply.Result.Success, reply.Result.Message);
        Assert.Equal("acme.uploaded", reply.Result.ExtensionId);
        Assert.True(File.Exists(Path.Combine(_extensionsFolder, "acme.uploaded", "1.0.0", ExtensionManifest.FileName)));
        Assert.Empty(Directory.GetFiles(_uploadFolder));
    }

    [Fact]
    public async Task A_file_downloaded_in_pieces_is_the_file_on_the_printer_and_the_temporary_file_is_removed()
    {
        var session = await StartPrinterAsync();
        var content = Enumerable.Range(0, 150_000).Select(i => (byte)i).ToArray();
        session.Stored["part.gcode"] = content;

        var started = await Ask(new DownloadPrinterFileRequest(_printer.PrinterId, "part.gcode"));
        var received = new List<byte>();
        var sequence = 0;
        byte[] piece;
        while ((piece = (await Ask(new DownloadChunkRequest(started.DownloadId, sequence++))).Data).Length > 0)
        {
            received.AddRange(piece);
        }

        Assert.Equal(content.Length, started.Length);
        Assert.True(sequence > 2);
        Assert.Equal(content, received);
        Assert.Empty(Directory.GetFiles(_downloadFolder));
    }

    [Fact]
    public async Task A_file_the_printer_does_not_have_is_an_error_and_leaves_nothing_behind()
    {
        await StartPrinterAsync();

        var answer = await Send(new DownloadPrinterFileRequest(_printer.PrinterId, "missing.gcode"));

        Assert.False(answer.Succeeded);
        Assert.Equal(NotFoundException.Uri, answer.Error!.TypeUri);
        Assert.Empty(Directory.GetFiles(_downloadFolder));
    }

    [Fact]
    public async Task An_aborted_download_is_discarded_and_cannot_be_read_further()
    {
        var session = await StartPrinterAsync();
        session.Stored["part.gcode"] = new byte[100_000];
        var started = await Ask(new DownloadPrinterFileRequest(_printer.PrinterId, "part.gcode"));
        await Ask(new DownloadChunkRequest(started.DownloadId, 0));

        await Ask(new AbortDownloadRequest(started.DownloadId));
        var answer = await Send(new DownloadChunkRequest(started.DownloadId, 1));

        Assert.False(answer.Succeeded);
        Assert.Equal(ValidationException.Uri, answer.Error!.TypeUri);
        Assert.Empty(Directory.GetFiles(_downloadFolder));
    }

    [Fact]
    public async Task Pieces_sent_together_are_stored_in_order_whatever_order_they_arrive_in()
    {
        var session = await StartPrinterAsync();
        var started = await Ask(new BeginUploadRequest(6, ChunksInFlight: 100));
        Assert.Equal(8, started.ChunksInFlight);

        await Ask(new UploadChunkRequest(started.UploadId, 2, [5, 6]));
        await Ask(new UploadChunkRequest(started.UploadId, 1, [3, 4]));
        await Ask(new UploadChunkRequest(started.UploadId, 0, [1, 2]));
        await Ask(new StorePrinterFileRequest(_printer.PrinterId, started.UploadId, "part.gcode"));

        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, session.Stored["part.gcode"]);
    }

    [Fact]
    public async Task An_upload_with_a_missing_piece_is_not_stored()
    {
        var session = await StartPrinterAsync();
        var started = await Ask(new BeginUploadRequest(null, ChunksInFlight: 8));
        await Ask(new UploadChunkRequest(started.UploadId, 1, [3, 4]));

        Assert.False((await Send(new UploadChunkRequest(started.UploadId, 1, [3, 4]))).Succeeded);
        Assert.False((await Send(new UploadChunkRequest(started.UploadId, 8, [9]))).Succeeded);
        Assert.False((await Send(new StorePrinterFileRequest(_printer.PrinterId, started.UploadId, "part.gcode"))).Succeeded);

        Assert.Empty(session.Stored);
        Assert.Empty(Directory.GetFiles(_uploadFolder));
    }

    [Fact]
    public async Task Transfers_are_discarded_when_the_connection_is_lost()
    {
        var session = await StartPrinterAsync();
        session.Stored["part.gcode"] = [1, 2, 3];
        var connection = _dispatcher.Connect(_ => { });
        await Ask(new BeginUploadRequest(3));
        await Ask(new DownloadPrinterFileRequest(_printer.PrinterId, "part.gcode"));

        connection.Dispose();

        Assert.Empty(Directory.GetFiles(_uploadFolder));
        Assert.Empty(Directory.GetFiles(_downloadFolder));
    }

    [Fact]
    public async Task An_old_connection_that_ends_late_keeps_the_transfers_of_the_new_one()
    {
        var old = _dispatcher.Connect(_ => { });
        using var connection = _dispatcher.Connect(_ => { });
        var started = await Ask(new BeginUploadRequest(3));

        old.Dispose();

        await Ask(new UploadChunkRequest(started.UploadId, 0, [1, 2, 3]));
    }

    [Fact]
    public async Task A_connection_opened_while_the_transfers_of_a_lost_one_are_discarded_keeps_its_own()
    {
        var session = await StartPrinterAsync();
        session.Stored["part.gcode"] = [1, 2, 3];
        AgentRequestDispatcher? dispatcher = null;
        Task<AgentReplyEnvelope>? started = null;
        Task<AgentReplyEnvelope> Dispatch(AgentRequest request) =>
            dispatcher!.DispatchAsync(new AgentRequestEnvelope(Guid.NewGuid(), Guid.NewGuid(), request), TestContext.Current.CancellationToken);
        using var uploads = new AgentUploads(_uploadFolder)
        {
            OpenFile = path => new ClosingStream(path, () =>
            {
                // Without protection the new connection opens, and starts its download, within this wait.
                started = Task.Run(() =>
                {
                    dispatcher!.Connect(_ => { });
                    return Dispatch(new DownloadPrinterFileRequest(_printer.PrinterId, "part.gcode"));
                });
                started.Wait(TimeSpan.FromMilliseconds(500));
            }),
        };
        using var own = dispatcher = new AgentRequestDispatcher(_worker, uploads, _downloads, _hub);
        var lost = dispatcher.Connect(_ => { });
        await Dispatch(new BeginUploadRequest(3));

        lost.Dispose();

        var download = Assert.IsType<DownloadStartedReply>((await started!).Reply);
        var piece = await Dispatch(new DownloadChunkRequest(download.DownloadId, 0));
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.IsType<DownloadChunkReply>(piece.Reply).Data);
    }

    [Fact]
    public async Task An_upload_cancelled_while_it_starts_is_not_kept()
    {
        using var stop = new CancellationTokenSource();
        using var uploads = new AgentUploads(_uploadFolder)
        {
            OpenFile = path =>
            {
                stop.Cancel();
                return new FileStream(path, FileMode.CreateNew);
            },
        };
        using var dispatcher = new AgentRequestDispatcher(_worker, uploads, _downloads, _hub);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatcher.DispatchAsync(
            new AgentRequestEnvelope(Guid.NewGuid(), Guid.NewGuid(), new BeginUploadRequest(3)), stop.Token));

        Assert.Empty(Directory.GetFiles(_uploadFolder));
    }

    [Fact]
    public async Task An_error_the_app_understands_comes_back_as_an_error_not_an_exception()
    {
        await StartPrinterAsync();

        var answer = await Send(new SendConsoleCommandRequest(_printer.PrinterId, "FOO"));

        Assert.False(answer.Succeeded);
        Assert.Null(answer.Reply);
        Assert.Equal(ValidationException.Uri, answer.Error!.TypeUri);
        Assert.Contains("FOO", answer.Error.Errors!["command"]);
        Assert.IsType<ValidationException>(answer.Error.ToException());
    }

    [Fact]
    public async Task An_aborted_upload_is_discarded_and_cannot_be_stored()
    {
        var session = await StartPrinterAsync();
        var started = await Ask(new BeginUploadRequest(6));
        await Ask(new UploadChunkRequest(started.UploadId, 0, [1, 2, 3]));

        await Ask(new AbortUploadRequest(started.UploadId));
        var answer = await Send(new StorePrinterFileRequest(_printer.PrinterId, started.UploadId, "part.gcode"));

        Assert.False(answer.Succeeded);
        Assert.Empty(session.Stored);
        Assert.Empty(Directory.GetFiles(_uploadFolder));
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("resume")]
    [InlineData("stop")]
    [InlineData("trust")]
    [InlineData("delete")]
    [InlineData("download")]
    public async Task A_command_for_a_printer_without_a_session_is_an_error_not_an_ack(string command)
    {
        var unknown = Guid.NewGuid();
        AgentRequest request = command switch
        {
            "pause" => new PausePrintRequest(unknown),
            "resume" => new ResumePrintRequest(unknown),
            "stop" => new StopPrintRequest(unknown),
            "trust" => new TrustPrinterIdentityRequest(unknown, "AB12"),
            "delete" => new DeletePrinterFileRequest(unknown, "a.gcode"),
            "download" => new DownloadPrinterFileRequest(unknown, "a.gcode"),
            _ => throw new ArgumentOutOfRangeException(nameof(command), command, null),
        };

        var answer = await Send(request);

        Assert.False(answer.Succeeded);
        Assert.Equal(NotFoundException.Uri, answer.Error!.TypeUri);
    }

    public static TheoryData<string, string> RefusedFileNames()
    {
        var cases = new TheoryData<string, string>();
        foreach (var command in new[] { "start", "plan", "details", "thumbnail", "delete", "download", "find", "store" })
        {
            foreach (var name in new[] { "", "..", "../printer.cfg", "a\\..\\printer.cfg", "a\nb.gcode", new string('a', 1025) })
            {
                cases.Add(command, name);
            }
        }

        cases.Add("store", "folder/a.gcode");
        return cases;
    }

    // A remote agent cannot rely on the server having checked the name.
    [Theory]
    [MemberData(nameof(RefusedFileNames))]
    public async Task A_file_name_that_is_not_one_never_reaches_the_connector(string command, string name)
    {
        var session = await StartPrinterAsync();
        var printerId = _printer.PrinterId;
        AgentRequest request = command switch
        {
            "start" => new StartPrintRequest(printerId, name),
            "plan" => new GetPrintStartPlanRequest(printerId, name),
            "details" => new GetPrinterFileDetailsRequest(printerId, ["a.gcode", name]),
            "thumbnail" => new GetPrintThumbnailRequest(printerId, name),
            "delete" => new DeletePrinterFileRequest(printerId, name),
            "download" => new DownloadPrinterFileRequest(printerId, name),
            "find" => new FindPrinterFileRequest(printerId, name),
            "store" => new StorePrinterFileRequest(printerId, await UploadAsync(), name),
            _ => throw new ArgumentOutOfRangeException(nameof(command), command, null),
        };

        var answer = await Send(request);

        Assert.False(answer.Succeeded);
        Assert.Equal(ValidationException.Uri, answer.Error!.TypeUri);
        Assert.Empty(session.Calls);
        Assert.Empty(session.Stored);
        Assert.Empty(Directory.Exists(_uploadFolder) ? Directory.GetFiles(_uploadFolder) : []);
    }

    [Fact]
    public async Task Start_choices_and_batches_out_of_bounds_never_reach_the_connector()
    {
        var session = await StartPrinterAsync();
        var printerId = _printer.PrinterId;
        var options = Enumerable.Range(0, 33).ToDictionary(i => $"option{i}", _ => "true");
        var names = Enumerable.Range(0, 51).Select(i => $"{i}.gcode").ToList();

        foreach (var request in new AgentRequest[]
        {
            new StartPrintRequest(printerId, "a.gcode") { Choices = new PrintStartChoices(0) },
            new StartPrintRequest(printerId, "a.gcode") { Choices = new PrintStartChoices(1, options) },
            new GetPrinterFileDetailsRequest(printerId, names),
            new GetPrinterFileDetailsRequest(printerId, null!),
        })
        {
            var answer = await Send(request);

            Assert.False(answer.Succeeded);
            Assert.Equal(ValidationException.Uri, answer.Error!.TypeUri);
        }

        Assert.Empty(session.Calls);
    }

    [Fact]
    public async Task A_file_in_a_folder_is_named_by_its_path()
    {
        var session = await StartPrinterAsync();

        await Ask(new StartPrintRequest(_printer.PrinterId, "folder/v1..2.gcode"));
        await Ask(new DeletePrinterFileRequest(_printer.PrinterId, "/cache/a.3mf"));

        Assert.Equal(["start:folder/v1..2.gcode", "delete:/cache/a.3mf"], session.Calls);
    }

    private async Task<Guid> UploadAsync()
    {
        var started = await Ask(new BeginUploadRequest(3));
        await Ask(new UploadChunkRequest(started.UploadId, 0, [1, 2, 3]));
        return started.UploadId;
    }

    [Fact]
    public async Task A_file_on_the_printer_is_overwritten_only_when_the_request_says_so()
    {
        var session = await StartPrinterAsync();
        Assert.Equal(10, (await Ask(new FindPrinterFileRequest(_printer.PrinterId, "a.gcode"))).File?.FileSize);
        Assert.Null((await Ask(new FindPrinterFileRequest(_printer.PrinterId, "b.gcode"))).File);

        var refused = await Send(new StorePrinterFileRequest(_printer.PrinterId, await UploadAsync(), "a.gcode"));

        Assert.IsType<FileExistsException>(refused.Error!.ToException());
        Assert.Empty(session.Stored);
        Assert.Empty(Directory.GetFiles(_uploadFolder));

        await Ask(new StorePrinterFileRequest(_printer.PrinterId, await UploadAsync(), "a.gcode") { Overwrite = true });

        Assert.Equal(new byte[] { 1, 2, 3 }, session.Stored["a.gcode"]);
    }

    [Fact]
    public async Task Using_an_unknown_upload_is_an_error()
    {
        await StartPrinterAsync();

        var answer = await Send(new StorePrinterFileRequest(_printer.PrinterId, Guid.NewGuid(), "part.gcode"));

        Assert.False(answer.Succeeded);
        Assert.Equal(ValidationException.Uri, answer.Error!.TypeUri);
    }

    [Fact]
    public async Task Cancellation_is_thrown_not_turned_into_an_error()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _dispatcher.DispatchAsync(
            new AgentRequestEnvelope(AgentId, Guid.NewGuid(), new ApplyPrinterProfilesRequest([_printer])), cancelled.Token));
    }

    [Fact]
    public async Task Telemetry_of_watched_printers_and_recorded_events_are_published_as_notifications()
    {
        var session = await StartPrinterAsync();
        await Ask(new SetWatchedPrintersRequest([_printer.PrinterId]));

        session.Telemetry!.Send(new PrinterTelemetry(_printer.PrinterId) { State = UniversalPrinterState.Printing });

        Assert.Contains(Notified<PrinterTelemetryReported>(), n => n.Telemetry.State == UniversalPrinterState.Printing);
        Assert.Contains(Notified<PrinterEventRecorded>(), n => n.PrinterId == _printer.PrinterId);
    }

    [Fact]
    public async Task Telemetry_of_printers_nobody_watches_is_not_published_but_events_are()
    {
        var session = await StartPrinterAsync();
        await Ask(new SetWatchedPrintersRequest([_printer.PrinterId]));
        await Ask(new SetWatchedPrintersRequest([]));

        session.Telemetry!.Send(new PrinterTelemetry(_printer.PrinterId) { State = UniversalPrinterState.Printing });

        Assert.Empty(Notified<PrinterTelemetryReported>());
        Assert.Contains(Notified<PrinterEventRecorded>(), n => n.PrinterId == _printer.PrinterId);
    }

    [Fact]
    public async Task Console_lines_of_an_open_console_are_published_until_it_closes()
    {
        await StartPrinterAsync();
        await Ask(new SetWatchedPrintersRequest([_printer.PrinterId]) { ConsolePrinterIds = [_printer.PrinterId] });
        await Ask(new SendConsoleCommandRequest(_printer.PrinterId, "M105"));
        Assert.All(Notified<PrinterConsoleLineRecorded>(), n => Assert.Equal(_printer.PrinterId, n.PrinterId));
        var sent = Notified<PrinterConsoleLineRecorded>().Count;
        Assert.NotEqual(0, sent);

        await Ask(new SetWatchedPrintersRequest([_printer.PrinterId]));
        await Ask(new SendConsoleCommandRequest(_printer.PrinterId, "M106"));

        Assert.Equal(sent, Notified<PrinterConsoleLineRecorded>().Count);
    }

    private PrinterTelemetry Heating(double? nozzle, double target = 210, UniversalPrinterState state = UniversalPrinterState.Printing) =>
        new(_printer.PrinterId)
        {
            State = state,
            Temperatures = [new TemperatureSensor(TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, nozzle) { Target = target }],
        };

    private List<double?> NozzleSent() =>
        Notified<PrinterTelemetryReported>().Select(n => n.Telemetry.Temperatures.Single().Current).ToList();

    [Fact]
    public async Task A_printer_that_reports_often_is_sent_about_once_a_second_and_its_last_values_always_arrive()
    {
        var session = await StartPrinterAsync();
        await Ask(new SetWatchedPrintersRequest([_printer.PrinterId]));

        for (var i = 1; i <= 40; i++)
        {
            session.Telemetry!.Send(Heating(nozzle: i));
            _time.Advance(TimeSpan.FromMilliseconds(250));
        }

        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal([1, 4, 8, 11, 15, 18, 22, 26, 29, 33, 36, 40], NozzleSent());
    }

    [Fact]
    public async Task A_printer_that_reports_once_a_second_does_not_stay_behind_after_a_change_in_between()
    {
        var session = await StartPrinterAsync();
        await Ask(new SetWatchedPrintersRequest([_printer.PrinterId]));
        session.Telemetry!.Send(Heating(1));
        _time.Advance(TimeSpan.FromMilliseconds(500));
        session.Telemetry!.Send(Heating(2, target: 0));
        _time.Advance(TimeSpan.FromMilliseconds(500));
        for (var i = 3; i <= 12; i++)
        {
            session.Telemetry!.Send(Heating(i, target: 0));
            _time.Advance(TimeSpan.FromSeconds(1));
        }

        session.Telemetry!.Send(Heating(13, target: 0));

        // Every report was sent, the last one without waiting.
        Assert.Equal(Enumerable.Range(1, 13).Select(i => (double?)i), NozzleSent());
    }

    [Fact]
    public async Task A_change_of_state_target_or_condition_is_sent_at_once()
    {
        var session = await StartPrinterAsync();
        await Ask(new SetWatchedPrintersRequest([_printer.PrinterId]));
        session.Telemetry!.Send(Heating(1));
        session.Telemetry!.Send(Heating(2));

        session.Telemetry!.Send(Heating(3, target: 0));
        session.Telemetry!.Send(Heating(4, target: 0, state: UniversalPrinterState.Paused));
        var warned = Heating(5, target: 0, state: UniversalPrinterState.Paused);
        warned.Conditions = [new PrinterCondition("filament.out", PrinterSeverity.Warning, "Out of filament")];
        session.Telemetry!.Send(warned);
        _time.Advance(TimeSpan.FromSeconds(5));

        // The second report was replaced by the third, and must not arrive after it.
        Assert.Equal([1, 3, 4, 5], NozzleSent());
    }

    [Fact]
    public async Task A_history_sample_is_not_lost_when_a_newer_report_replaces_the_one_it_came_with()
    {
        var session = await StartPrinterAsync();
        await Ask(new SetWatchedPrintersRequest([_printer.PrinterId]));
        session.Telemetry!.Send(Heating(nozzle: null));

        session.Telemetry!.Send(Heating(60));
        session.Telemetry!.Send(Heating(61));
        _time.Advance(TimeSpan.FromSeconds(1));

        var sent = Notified<PrinterTelemetryReported>();
        Assert.Equal([null, 61], NozzleSent());
        Assert.Null(sent[0].Sample);
        Assert.Equal(60, Assert.Single(sent[1].Sample!.Readings).Value);
    }

    [Fact]
    public async Task Nothing_that_waited_is_sent_once_the_printer_is_no_longer_watched()
    {
        var session = await StartPrinterAsync();
        await Ask(new SetWatchedPrintersRequest([_printer.PrinterId]));
        session.Telemetry!.Send(Heating(1));
        session.Telemetry!.Send(Heating(2));

        await Ask(new SetWatchedPrintersRequest([]));
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal([1], NozzleSent());
    }

    [Fact]
    public async Task Console_lines_of_a_printer_whose_console_nobody_has_open_are_not_published_but_kept()
    {
        await StartPrinterAsync();
        await Ask(new SetWatchedPrintersRequest([_printer.PrinterId]));

        await Ask(new SendConsoleCommandRequest(_printer.PrinterId, "M105"));

        Assert.Empty(Notified<PrinterConsoleLineRecorded>());
        var page = (await Ask(new GetPrinterConsoleRequest(_printer.PrinterId, null, 10))).Page;
        Assert.Contains(page.Lines, l => l.Text.Contains("M105", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_request_this_agent_does_not_know_is_answered_with_an_error_that_names_it()
    {
        var correlationId = Guid.NewGuid();
        var json = $$"""{"agentId":"{{AgentId}}","correlationId":"{{correlationId}}","request":{"$type":"print.teleport"} }""";
        var envelope = JsonSerializer.Deserialize<AgentRequestEnvelope>(json, AgentWire.Json)!;

        var answer = AgentWire.Cross(await _dispatcher.DispatchAsync(envelope, Ct));

        Assert.Equal(correlationId, answer.CorrelationId);
        var error = Assert.IsType<ValidationException>(answer.Error!.ToException());
        Assert.Equal("This agent does not understand 'print.teleport'. Update the agent.", error.Message);
    }

    [Fact]
    public async Task State_changes_are_published_for_printers_nobody_watches_once_per_change()
    {
        var session = await StartPrinterAsync();

        session.Telemetry!.Send(new PrinterTelemetry(_printer.PrinterId)
        {
            State = UniversalPrinterState.Printing,
            PrintStatus = new PrintStatus { FileName = "benchy.gcode" },
        });
        session.Telemetry!.Send(new PrinterTelemetry(_printer.PrinterId) { State = UniversalPrinterState.Printing });
        session.Telemetry!.Send(new PrinterTelemetry(_printer.PrinterId) { State = UniversalPrinterState.Completed });

        Assert.Empty(Notified<PrinterTelemetryReported>());
        var changes = Notified<PrinterStateChanged>().Where(n => n.PrinterId == _printer.PrinterId).ToList();
        Assert.Equal(
            [UniversalPrinterState.Printing, UniversalPrinterState.Completed],
            changes.Select(c => c.Current).Where(s => s is UniversalPrinterState.Printing or UniversalPrinterState.Completed));
        var printing = Assert.Single(changes, c => c.Current == UniversalPrinterState.Printing);
        Assert.Equal("benchy.gcode", printing.FileName);
        Assert.Equal(UniversalPrinterState.Printing, Assert.Single(changes, c => c.Current == UniversalPrinterState.Completed).Previous);
    }

    [Fact]
    public async Task Telemetry_is_published_with_the_history_sample_stored_from_it()
    {
        var session = await StartPrinterAsync();
        await Ask(new SetWatchedPrintersRequest([_printer.PrinterId]));

        session.Telemetry!.Send(new PrinterTelemetry(_printer.PrinterId)
        {
            State = UniversalPrinterState.Printing,
            Temperatures = [new TemperatureSensor(TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, 210), new TemperatureSensor(TemperatureSensorIds.Bed, TemperatureRole.Bed, 60)],
        });

        var reported = Assert.Single(Notified<PrinterTelemetryReported>(), n => n.Sample is not null);
        Assert.Equal(
            [TemperatureSensorIds.Nozzle, TemperatureSensorIds.Bed],
            reported.Sample!.Readings.Select(r => r.Key));
    }

    [Fact]
    public async Task The_backfill_holds_the_last_snapshot_and_history_even_of_printers_nobody_watched()
    {
        var session = await StartPrinterAsync();
        session.Telemetry!.Send(new PrinterTelemetry(_printer.PrinterId)
        {
            State = UniversalPrinterState.Printing,
            Temperatures = [new TemperatureSensor(TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, 210)],
        });
        var unknown = Guid.NewGuid();

        var reply = await Ask(new GetPrinterBackfillRequest(
            [new PrinterBackfillQuery(_printer.PrinterId, null), new PrinterBackfillQuery(unknown, null)]));

        Assert.Equal([_printer.PrinterId, unknown], reply.Printers.Select(p => p.PrinterId));
        var known = reply.Printers[0];
        Assert.Equal(UniversalPrinterState.Printing, known.Current.State);
        Assert.Equal(210, Assert.Single(Assert.Single(known.History).Readings).Value);
        Assert.Equal(UniversalPrinterState.Offline, reply.Printers[1].Current.State);
        Assert.Empty(reply.Printers[1].History);
    }

    [Fact]
    public async Task The_backfill_after_the_last_sample_has_no_history()
    {
        var session = await StartPrinterAsync();
        session.Telemetry!.Send(new PrinterTelemetry(_printer.PrinterId) { State = UniversalPrinterState.Idle, Temperatures = [new TemperatureSensor(TemperatureSensorIds.Bed, TemperatureRole.Bed, 60)] });
        var first = await Ask(new GetPrinterBackfillRequest([new PrinterBackfillQuery(_printer.PrinterId, null)]));
        var last = Assert.Single(first.Printers[0].History).Time;

        var again = await Ask(new GetPrinterBackfillRequest([new PrinterBackfillQuery(_printer.PrinterId, last)]));

        Assert.Empty(again.Printers[0].History);
        Assert.Equal(60, Assert.Single(again.Printers[0].Current.Temperatures).Current);
    }

    [Fact]
    public async Task Turning_an_extension_off_announces_the_new_connector_list()
    {
        await StartPrinterAsync();

        await Ask(new SetExtensionEnabledRequest("acme.fake", false));

        Assert.Empty(Assert.Single(Notified<ConnectorsChanged>()).Connectors);
        Assert.Empty((await Ask(new GetConnectorsRequest())).Connectors);
    }

    private void Report(StoringSession session, UniversalPrinterState state) =>
        session.Telemetry!.Send(new PrinterTelemetry(_printer.PrinterId)
        {
            State = state,
            PrintStatus = new PrintStatus { FileName = "a.gcode", TotalDuration = TimeSpan.FromMinutes(5) },
        });

    [Fact]
    public async Task A_new_connection_gets_the_last_change_of_each_printer_as_seen_after_a_gap()
    {
        var session = await StartPrinterAsync();
        Report(session, UniversalPrinterState.Printing);
        Report(session, UniversalPrinterState.Completed);
        var missed = Notified<PrinterStateChanged>()[^1];
        var received = new List<AgentNotification>();

        using var connection = _dispatcher.Connect(received.Add);

        Assert.Equal(UniversalPrinterState.Printing, missed.Previous);
        Assert.Equal(missed with { Previous = null }, Assert.Single(received.OfType<PrinterStateChanged>()));
    }

    [Theory]
    [InlineData(UniversalPrinterState.Offline)]
    [InlineData(UniversalPrinterState.Connecting)]
    [InlineData(UniversalPrinterState.Preparing)]
    [InlineData(UniversalPrinterState.Idle)]
    public async Task A_new_connection_also_gets_how_the_print_ended_when_the_state_now_does_not_tell(UniversalPrinterState now)
    {
        var session = await StartPrinterAsync();
        Report(session, UniversalPrinterState.Printing);
        Report(session, UniversalPrinterState.Completed);
        Report(session, UniversalPrinterState.Offline);
        Report(session, UniversalPrinterState.Connecting);
        Report(session, now);
        var received = new List<AgentNotification>();

        using var connection = _dispatcher.Connect(received.Add);

        var states = received.OfType<PrinterStateChanged>().ToList();
        Assert.Equal([UniversalPrinterState.Completed, now], states.Select(s => s.Current));
        Assert.All(states, s => Assert.Null(s.Previous));
    }

    [Fact]
    public async Task A_connection_gets_changes_after_the_ones_sent_again_until_it_is_disposed()
    {
        var session = await StartPrinterAsync();
        Report(session, UniversalPrinterState.Printing);
        var received = new List<AgentNotification>();
        var connection = _dispatcher.Connect(received.Add);

        Report(session, UniversalPrinterState.Paused);
        connection.Dispose();
        Report(session, UniversalPrinterState.Completed);

        Assert.Equal(
            [(null, UniversalPrinterState.Printing), (UniversalPrinterState.Printing, UniversalPrinterState.Paused)],
            received.OfType<PrinterStateChanged>().Select(s => (s.Previous, s.Current)));
    }

    [Fact]
    public async Task A_change_reported_while_states_are_sent_again_comes_after_them()
    {
        var session = await StartPrinterAsync();
        Report(session, UniversalPrinterState.Printing);
        Report(session, UniversalPrinterState.Offline);
        var received = new List<AgentNotification>();
        Task? meanwhile = null;

        using var connection = _dispatcher.Connect(n =>
        {
            meanwhile ??= Task.Run(() => Report(session, UniversalPrinterState.Completed), Ct);
            received.Add(n);
        });
        await meanwhile!;

        Assert.Equal(
            [UniversalPrinterState.Printing, UniversalPrinterState.Offline, UniversalPrinterState.Completed],
            received.OfType<PrinterStateChanged>().Select(s => s.Current));
    }

    [Fact]
    public async Task A_connection_that_fails_while_states_are_sent_again_gets_nothing_more()
    {
        var session = await StartPrinterAsync();
        Report(session, UniversalPrinterState.Printing);
        var calls = 0;

        Assert.Throws<IOException>(() => _dispatcher.Connect(_ =>
        {
            calls++;
            throw new IOException("The connection closed.");
        }));
        Report(session, UniversalPrinterState.Completed);

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Disposing_an_old_connection_again_leaves_the_new_one_connected()
    {
        var session = await StartPrinterAsync();
        var received = new List<AgentNotification>();
        Action<AgentNotification> send = received.Add;
        var old = _dispatcher.Connect(send);
        old.Dispose();
        using var connection = _dispatcher.Connect(send);

        old.Dispose();
        Report(session, UniversalPrinterState.Printing);

        Assert.Equal(UniversalPrinterState.Printing, received.OfType<PrinterStateChanged>().Last().Current);
    }

    [Fact]
    public async Task A_printer_the_agent_no_longer_runs_is_not_sent_to_a_new_connection()
    {
        var session = await StartPrinterAsync();
        Report(session, UniversalPrinterState.Printing);
        await Ask(new ApplyPrinterProfilesRequest([]));
        var received = new List<AgentNotification>();

        using var connection = _dispatcher.Connect(received.Add);

        Assert.Empty(received.OfType<PrinterStateChanged>());
    }

    [Fact]
    public async Task A_new_connection_gets_the_action_lists_that_have_not_changed_again()
    {
        var session = await StartPrinterAsync();
        session.Actions = [new PrinterActionDescriptor("light", "Light", PrinterActionKind.Button, PrinterActionDanger.Low, [])];
        Report(session, UniversalPrinterState.Idle);
        session.RaiseActionsChanged();
        using (_dispatcher.Connect(_ => { }))
        {
        }

        var received = new List<AgentNotification>();

        using var connection = _dispatcher.Connect(received.Add);

        Assert.Equal(["light"], Assert.Single(received.OfType<PrinterActionsOffered>()).ActionIds);
    }

    [Fact]
    public async Task A_new_connection_gets_the_connectors_as_they_are_now()
    {
        await StartPrinterAsync();
        var before = new List<AgentNotification>();
        using (_dispatcher.Connect(before.Add))
        {
        }

        await Ask(new SetExtensionEnabledRequest("acme.fake", false));
        var after = new List<AgentNotification>();
        using var connection = _dispatcher.Connect(after.Add);

        Assert.Equal("acme.fake", Assert.Single(Assert.Single(before.OfType<ConnectorsChanged>()).Connectors).Id);
        Assert.Empty(Assert.Single(after.OfType<ConnectorsChanged>()).Connectors);
    }

    [Fact]
    public async Task Changed_connectors_are_reported_also_when_a_printer_cannot_start_with_them()
    {
        await StartPrinterAsync();
        await Ask(new SetExtensionEnabledRequest("acme.fake", false));
        _sessionsFail = true;

        await Record.ExceptionAsync(() => Ask(new SetExtensionEnabledRequest("acme.fake", true)));

        Assert.Equal("acme.fake", Assert.Single(Notified<ConnectorsChanged>()[^1].Connectors).Id);
    }

    [Fact]
    public async Task After_the_dispatcher_is_disposed_it_forwards_nothing_more()
    {
        var session = await StartPrinterAsync();
        _dispatcher.Dispose();
        var before = Notified<PrinterEventRecorded>().Count;

        session.Telemetry!.Send(new PrinterTelemetry(_printer.PrinterId) { State = UniversalPrinterState.Paused });

        Assert.Equal(before, Notified<PrinterEventRecorded>().Count);
    }

    [Fact]
    public void A_subscriber_that_throws_does_not_stop_the_others()
    {
        var hub = new AgentNotificationHub();
        var received = 0;
        hub.Published += _ => throw new InvalidOperationException("broken listener");
        hub.Published += _ => received++;

        hub.Publish(new ConnectorsChanged([]));

        Assert.Equal(1, received);
    }

    /// <summary>A file stream that calls back once, right after its file was closed.</summary>
    private sealed class ClosingStream : FileStream
    {
        private Action? _closed;

        public ClosingStream(string path, Action closed)
            : base(path, FileMode.CreateNew)
        {
            _closed = closed;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            Interlocked.Exchange(ref _closed, null)?.Invoke();
        }
    }
}
