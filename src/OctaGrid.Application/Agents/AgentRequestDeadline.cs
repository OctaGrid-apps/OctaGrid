using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Requests;

namespace OctaGrid.Application.Agents;

/// <summary>
/// How long an agent may take to answer each request. Every <see cref="IAgentLink"/> sends its requests through
/// <see cref="SendAsync"/>, so a request ends the same way whether the agent runs in this process or far away.
/// </summary>
/// <remarks>
/// The deadlines are for an agent that is connected but silent. They are longer than the limits connectors and callers
/// set themselves, because those know better what went wrong.
/// </remarks>
public static class AgentRequestDeadline
{
    private static readonly TimeSpan FromMemory = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ShortPrinterCall = TimeSpan.FromMinutes(1);

    // A printer can be slow to list or read many files, and applying printers or extensions stops sessions one by one.
    private static readonly TimeSpan LongWork = TimeSpan.FromMinutes(5);

    // The Moonraker connector waits ten minutes, because pause, resume and cancel are often macros that heat or wait.
    // A start then also reads the print's picture before it answers, which can take another 70 seconds.
    private static readonly TimeSpan PrintCommand = TimeSpan.FromMinutes(12);

    // One request covers the whole copy between agent and printer: 1 GiB at about 150 KB/s.
    private static readonly TimeSpan FileCopy = TimeSpan.FromHours(2);

    // How long a connector's own reaction to a cancelled request may keep the caller.
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(5);

    /// <summary>How long to wait for the reply to a request.</summary>
    /// <returns>
    /// <see cref="Timeout.InfiniteTimeSpan"/> for console commands and actions: they answer when the printer has finished,
    /// and a calibration can take hours. They end when the caller cancels or the connection is lost.
    /// </returns>
    public static TimeSpan For(AgentRequest request) => request switch
    {
        SendConsoleCommandRequest or RunConfirmedPrinterActionRequest => Timeout.InfiniteTimeSpan,
        StorePrinterFileRequest or DownloadPrinterFileRequest => FileCopy,
        _ when IsPrintCommand(request) => PrintCommand,
        ListPrinterFilesRequest or FindPrinterFileRequest or GetPrinterFileDetailsRequest or GetPrintThumbnailRequest or GetPrintStartPlanRequest
            or GetPrintJobDetailsRequest or GetPrintJobPictureRequest or DeletePrinterFileRequest
            or ApplyPrinterProfilesRequest or InstallExtensionRequest or ApproveExtensionRequest or UninstallExtensionRequest
            or SetExtensionEnabledRequest or SetDeveloperFolderRequest or ReloadDeveloperExtensionsRequest => LongWork,
        GetPrinterActionsRequest or GetPrinterCameraRequest or TestConnectionRequest or DiscoverPrintersRequest or TrustPrinterIdentityRequest => ShortPrinterCall,
        _ => FromMemory,
    };

    /// <summary>Sends a request and waits for its answer until the request's deadline (<see cref="For"/>).</summary>
    /// <param name="envelope">The request and the agent it goes to.</param>
    /// <param name="time">Measures the deadline.</param>
    /// <param name="send">
    /// Hands the request to the agent and returns its answer. Its token is cancelled once nobody waits any more, also at
    /// the deadline. A network link then sends the agent a <see cref="CancelRequest"/>. It must return without blocking,
    /// because the deadline starts when it has returned.
    /// </param>
    /// <param name="cancellationToken">Ends the wait, whether or not the agent stops.</param>
    /// <exception cref="UnconfirmedCommandException">A print command got no answer in time, so the printer may have run it.</exception>
    /// <exception cref="AgentTimeoutException">Any other request got no answer in time.</exception>
    public static async Task<AgentReplyEnvelope> SendAsync(
        AgentRequestEnvelope envelope,
        TimeProvider time,
        Func<CancellationToken, Task<AgentReplyEnvelope>> send,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(send);

        // Not a linked source: disposing one waits for a callback that still runs, and a connector's may hang. This source
        // has no timer or parent, so it needs no disposing.
        var stop = new CancellationTokenSource();
        var forwarding = cancellationToken.UnsafeRegister(static source => ((CancellationTokenSource)source!).Cancel(), stop);
        try
        {
            var answer = send(stop.Token);

            // How the wait ended is read from the answer itself, so a TimeoutException of the transport is not taken for the
            // deadline. An answer that arrives together with the deadline is used on purpose: what really happened to a
            // print command is worth more than "unconfirmed".
            await ((Task)answer.WaitAsync(For(envelope.Request), time, cancellationToken)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (answer.IsCompleted)
            {
                return await answer;
            }

            _ = ObserveAsync(answer);

            // A push of printers that is only queued on the agent is gone after this, so it cannot run after the next one. A
            // connector's callback that fails or hangs must neither replace the error below nor keep the caller.
            var stopping = stop.CancelAsync();
            _ = ObserveAsync(stopping);
            await stopping.WaitAsync(StopLimit, time, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        finally
        {
            forwarding.Unregister();
        }

        cancellationToken.ThrowIfCancellationRequested();

        throw IsPrintCommand(envelope.Request)
            ? new UnconfirmedCommandException(
                "The agent did not answer in time, so the printer may or may not have taken the command. Check the printer before you try again.")
            : new AgentTimeoutException(
                envelope.AgentId,
                "The agent did not answer in time. It may still finish what was asked. Check that it is running before you try again.");
    }

    // Nobody reads how the task ends any more, and an unobserved failure would be reported as a crash.
    private static async Task ObserveAsync(Task abandoned) =>
        await abandoned.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    private static bool IsPrintCommand(AgentRequest request) =>
        request is StartPrintRequest or PausePrintRequest or ResumePrintRequest or StopPrintRequest
            or HomePrinterRequest or MovePrinterRequest or SetTemperatureRequest
            or ExtrudeFilamentRequest or EditFilamentRequest;
}
