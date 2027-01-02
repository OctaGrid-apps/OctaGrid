using OctaGrid.Application.Agents;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Testing;

namespace OctaGrid.Application.Tests;

/// <summary>Every request to an agent ends in a known time, whatever the agent does.</summary>
public sealed class AgentRequestDeadlineTests
{
    private static readonly Guid AgentId = Guid.NewGuid();
    private static readonly Guid PrinterId = Guid.NewGuid();
    private static readonly PrinterActionRun Run = new("home", new Dictionary<string, string>());

    // Only bounds a test that fails by waiting forever.
    private static readonly TimeSpan Patient = TimeSpan.FromSeconds(30);

    private readonly TaskCompletionSource<AgentReplyEnvelope> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualTimeProvider _time = new();
    private CancellationToken _agentToken;

    private Task<AgentReplyEnvelope> Send(AgentRequest request, CancellationTokenSource? caller = null) =>
        AgentRequestDeadline.SendAsync(
            new AgentRequestEnvelope(AgentId, Guid.NewGuid(), request),
            _time,
            token =>
            {
                _agentToken = token;
                return _answer.Task;
            },
            caller?.Token ?? TestContext.Current.CancellationToken);

    public static TheoryData<AgentRequest, TimeSpan> Deadlines => new()
    {
        { new GetConnectorsRequest(), TimeSpan.FromSeconds(30) },
        { new SetWatchedPrintersRequest([]), TimeSpan.FromSeconds(30) },
        { new UploadChunkRequest(Guid.Empty, 0, []), TimeSpan.FromSeconds(30) },
        // Longer than the 15 seconds a connector gives a camera that sends nothing.
        { new GetCameraFrameRequest(PrinterId, null), TimeSpan.FromSeconds(30) },
        { new GetPrinterCameraRequest(PrinterId), TimeSpan.FromMinutes(1) },
        { new GetPrinterActionsRequest(PrinterId), TimeSpan.FromMinutes(1) },
        { new TestConnectionRequest("acme", new Dictionary<string, string>()), TimeSpan.FromMinutes(1) },
        { new TrustPrinterIdentityRequest(PrinterId, "AB"), TimeSpan.FromMinutes(1) },
        { new ListPrinterFilesRequest(PrinterId), TimeSpan.FromMinutes(5) },
        { new FindPrinterFileRequest(PrinterId, "a.gcode"), TimeSpan.FromMinutes(5) },
        { new DeletePrinterFileRequest(PrinterId, "a.gcode"), TimeSpan.FromMinutes(5) },
        { new ApplyPrinterProfilesRequest([]), TimeSpan.FromMinutes(5) },
        { new InstallExtensionRequest(Guid.Empty), TimeSpan.FromMinutes(5) },
        // Longer than the ten minutes the Moonraker connector waits plus the picture of the started print (70 s).
        { new StartPrintRequest(PrinterId, "a.gcode"), TimeSpan.FromMinutes(12) },
        { new StopPrintRequest(PrinterId), TimeSpan.FromMinutes(12) },
        { new StorePrinterFileRequest(PrinterId, Guid.Empty, "a.gcode"), TimeSpan.FromHours(2) },
        { new DownloadPrinterFileRequest(PrinterId, "a.gcode"), TimeSpan.FromHours(2) },
        // These answer when the printer has finished, and a calibration can take hours.
        { new SendConsoleCommandRequest(PrinterId, "G28"), Timeout.InfiniteTimeSpan },
        { new RunConfirmedPrinterActionRequest(PrinterId, Run, PrinterActionDanger.Low), Timeout.InfiniteTimeSpan },
    };

    [Theory]
    [MemberData(nameof(Deadlines), DisableDiscoveryEnumeration = true)]
    public void Each_kind_of_request_has_a_deadline_that_leaves_the_printer_time_to_answer(AgentRequest request, TimeSpan expected) =>
        Assert.Equal(expected, AgentRequestDeadline.For(request));

    [Fact]
    public async Task An_agent_that_never_answers_fails_the_request_at_its_deadline_and_is_told_to_stop()
    {
        var request = new ListPrinterFilesRequest(PrinterId);
        var call = Send(request);

        _time.Advance(AgentRequestDeadline.For(request) - TimeSpan.FromSeconds(1));
        Assert.False(call.IsCompleted);
        Assert.False(_agentToken.IsCancellationRequested);
        _time.Advance(TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsAsync<AgentTimeoutException>(() => call.WaitAsync(Patient, TestContext.Current.CancellationToken));
        Assert.Equal(AgentId, error.AgentId);
        Assert.True(_agentToken.IsCancellationRequested);
    }

    public static TheoryData<AgentRequest> PrintCommands => new()
    {
        new StartPrintRequest(PrinterId, "a.gcode"),
        new PausePrintRequest(PrinterId),
        new ResumePrintRequest(PrinterId),
        new StopPrintRequest(PrinterId),
        new HomePrinterRequest(PrinterId),
        new MovePrinterRequest(PrinterId, MotionAxis.X, 1),
        new SetTemperatureRequest(PrinterId, "nozzle", 200),
        new ExtrudeFilamentRequest(PrinterId, "nozzle", 10),
        new EditFilamentRequest(PrinterId, new FilamentEdit("ams:0", "PLA", "FFFFFF", null, null)),
    };

    [Theory]
    [MemberData(nameof(PrintCommands), DisableDiscoveryEnumeration = true)]
    public async Task A_print_command_without_an_answer_is_unconfirmed_because_the_printer_may_have_run_it(AgentRequest command)
    {
        var call = Send(command);

        _time.Advance(TimeSpan.FromMinutes(12));

        await Assert.ThrowsAsync<UnconfirmedCommandException>(() => call.WaitAsync(Patient, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_console_command_is_waited_for_as_long_as_it_runs()
    {
        var call = Send(new SendConsoleCommandRequest(PrinterId, "BED_MESH_CALIBRATE"));

        _time.Advance(TimeSpan.FromHours(3));
        Assert.False(call.IsCompleted);
        _answer.SetResult(new AgentReplyEnvelope(Guid.Empty, new AgentAck()));

        Assert.IsType<AgentAck>((await call.WaitAsync(Patient, TestContext.Current.CancellationToken)).Reply);
    }

    [Fact]
    public async Task Cancelling_the_call_ends_the_wait_at_once_even_when_the_agent_ignores_it()
    {
        using var gone = new CancellationTokenSource();
        var call = Send(new ListPrinterFilesRequest(PrinterId), gone);

        await gone.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(Patient, TestContext.Current.CancellationToken));
        Assert.True(_agentToken.IsCancellationRequested);
    }

    [Fact]
    public async Task An_answer_that_comes_after_the_deadline_changes_nothing()
    {
        var call = Send(new GetConnectorsRequest());
        _time.Advance(TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<AgentTimeoutException>(() => call.WaitAsync(Patient, TestContext.Current.CancellationToken));

        _answer.SetException(new IOException("The connection closed."));

        await Assert.ThrowsAsync<AgentTimeoutException>(() => call);
    }

    [Fact]
    public async Task A_failure_of_the_transport_is_passed_on_unchanged()
    {
        var call = Send(new GetConnectorsRequest());

        _answer.SetException(new TimeoutException("The transport's own."));

        Assert.Equal("The transport's own.", (await Assert.ThrowsAsync<TimeoutException>(() => call)).Message);
    }

    [Fact]
    public async Task A_connector_that_fails_while_it_is_told_to_stop_does_not_hide_that_the_command_is_unconfirmed()
    {
        var call = Send(new PausePrintRequest(PrinterId));
        await using var failing = _agentToken.Register(() => throw new InvalidOperationException("The connector's own."));

        _time.Advance(TimeSpan.FromMinutes(12));

        await Assert.ThrowsAsync<UnconfirmedCommandException>(() => call.WaitAsync(Patient, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_connector_that_hangs_while_it_is_told_to_stop_does_not_keep_the_call()
    {
        using var released = new ManualResetEventSlim();
        var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = Send(new PausePrintRequest(PrinterId));
        _agentToken.Register(() =>
        {
            told.SetResult();
            released.Wait();
        });

        try
        {
            var waitsForTheConnector = _time.NextTimerCreated();
            _time.Advance(TimeSpan.FromMinutes(12));
            await told.Task.WaitAsync(Patient, TestContext.Current.CancellationToken);
            await waitsForTheConnector.WaitAsync(Patient, TestContext.Current.CancellationToken);
            _time.Advance(TimeSpan.FromSeconds(5));

            await Assert.ThrowsAsync<UnconfirmedCommandException>(() => call.WaitAsync(Patient, TestContext.Current.CancellationToken));
        }
        finally
        {
            released.Set();
        }
    }

    [Fact]
    public async Task An_answer_is_returned_while_a_callback_of_the_cancelled_call_still_hangs()
    {
        var token = TestContext.Current.CancellationToken;
        using var gone = new CancellationTokenSource();
        using var released = new ManualResetEventSlim();
        using var hanging = new ManualResetEventSlim();
        var answered = new AgentReplyEnvelope(Guid.Empty, new AgentAck());
        var cancelling = Task.CompletedTask;

        try
        {
            // On its own thread, so a call that blocks fails the test instead of hanging it.
            var call = Task.Run(
                () => AgentRequestDeadline.SendAsync(
                    new AgentRequestEnvelope(AgentId, Guid.NewGuid(), new GetConnectorsRequest()),
                    _time,
                    stop =>
                    {
                        stop.Register(() =>
                        {
                            hanging.Set();
                            released.Wait(CancellationToken.None);
                        });
                        cancelling = gone.CancelAsync();
                        hanging.Wait(CancellationToken.None);
                        return Task.FromResult(answered);
                    },
                    gone.Token),
                token);

            Assert.Same(answered, await call.WaitAsync(Patient, token));
        }
        finally
        {
            released.Set();
        }

        await cancelling.WaitAsync(Patient, token);
    }
}
