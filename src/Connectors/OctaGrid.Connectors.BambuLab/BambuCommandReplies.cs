using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using MQTTnet.Exceptions;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// Commands waiting for the printer's answer. The printer answers on the report topic with the command's name and
/// sequence id, a <c>result</c> ("success" or "fail", in either case) and sometimes a <c>reason</c>.
/// </summary>
internal sealed class BambuCommandReplies
{
    /// <summary>What a command fails with when nothing was sent.</summary>
    public const string NotConnectedMessage = "The printer is not connected.";

    private const string ConnectionLostMessage =
        "The connection to the printer was lost before it answered, so it may or may not run. Check the printer before you try again.";

    private readonly ConcurrentDictionary<string, TaskCompletionSource<BambuCommandReply>> _pending = new();

    /// <summary>Starts waiting for the answer to <paramref name="command"/>. Call before publishing it.</summary>
    public Task<BambuCommandReply> Expect(BambuCommand command)
    {
        var reply = new TaskCompletionSource<BambuCommandReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[Key(command.Name, command.SequenceId)] = reply;
        return reply.Task;
    }

    /// <summary>Stops waiting for the answer to <paramref name="command"/>.</summary>
    public void Forget(BambuCommand command) => _pending.TryRemove(Key(command.Name, command.SequenceId), out _);

    /// <summary>Waits for the answer <see cref="Expect"/> promised to a command that was sent, for at most <paramref name="timeout"/>.</summary>
    /// <param name="reply">The promised answer.</param>
    /// <param name="timeout">How long to wait.</param>
    /// <param name="required">Whether it is an error when the printer does not answer.</param>
    /// <param name="time">The clock.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <param name="unconfirmedWhenLost">Whether the caller has to know that the command may have run when the connection ends first, also when no answer is required.</param>
    /// <returns>The answer, or null when there was none in time and it is not required.</returns>
    /// <exception cref="UnconfirmedCommandException">
    /// A required answer did not come in time, or the connection ended first and <paramref name="required"/> or
    /// <paramref name="unconfirmedWhenLost"/> is set.
    /// </exception>
    /// <exception cref="NotFoundException">The connection ended first and neither is set.</exception>
    public static async Task<BambuCommandReply?> WaitAsync(
        Task<BambuCommandReply> reply, TimeSpan timeout, bool required, TimeProvider time, CancellationToken cancellationToken, bool unconfirmedWhenLost = false)
    {
        try
        {
            return await reply.WaitAsync(timeout, time, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return required
                ? throw new UnconfirmedCommandException(
                    $"The printer did not answer within {timeout.TotalSeconds:0} seconds, so it may or may not run. Check the printer before you try again.")
                : null;
        }
        catch (NotFoundException) when (required || unconfirmedWhenLost)
        {
            throw new UnconfirmedCommandException(ConnectionLostMessage);
        }
    }

    /// <summary>
    /// Waits for <paramref name="answer"/>, which the printer gives without the result <see cref="TryComplete"/> looks
    /// for, for at most <paramref name="timeout"/>.
    /// </summary>
    /// <param name="answer">Completes with the printer's answer.</param>
    /// <param name="reply">What <see cref="Expect"/> returned for the command, which fails when the connection ends.</param>
    /// <param name="timeout">How long to wait.</param>
    /// <param name="time">The clock.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>Whether the answer came in time.</returns>
    /// <exception cref="NotFoundException">The connection ended first.</exception>
    public static async Task<bool> WaitForAsync(
        Task answer, Task<BambuCommandReply> reply, TimeSpan timeout, TimeProvider time, CancellationToken cancellationToken)
    {
        try
        {
            var first = await Task.WhenAny(answer, reply).WaitAsync(timeout, time, cancellationToken).ConfigureAwait(false);
            await first.ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>Whether sending a command failed because of the connection, and not because the caller cancelled it.</summary>
    /// <param name="error">What the MQTT client threw.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    public static bool IsSendFailure(Exception error, CancellationToken cancellationToken) =>
        // MQTTnet reports a socket that was closed while it sent as a cancellation.
        error is MqttCommunicationException or ObjectDisposedException
        || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    /// <summary>What to throw when sending a command failed with <paramref name="error"/>.</summary>
    /// <param name="error">The failure of the MQTT client.</param>
    /// <param name="required">Whether the caller has to know if the printer took the command.</param>
    public static AppException SendFailure(Exception error, bool required) =>
        // A client that was not connected sent nothing; a connection that breaks while it sends may have delivered the command.
        required && error is not MqttClientNotConnectedException
            ? new UnconfirmedCommandException(ConnectionLostMessage)
            : new NotFoundException(NotConnectedMessage);

    /// <summary>Completes the command that the "print" object of a report answers, if it answers one.</summary>
    public bool TryComplete(JsonElement print)
    {
        if (print.ValueKind != JsonValueKind.Object
            || !TryGetText(print, "command", out var name)
            || !TryGetText(print, "sequence_id", out var sequenceId)
            || !TryGetText(print, "result", out var result)
            || !_pending.TryRemove(Key(name, sequenceId), out var reply))
        {
            return false;
        }

        TryGetText(print, "reason", out var reason);
        return reply.TrySetResult(new BambuCommandReply(result, reason));
    }

    /// <summary>Ends every wait with <paramref name="error"/>, for example when the connection drops.</summary>
    public void FailAll(Exception error)
    {
        foreach (var key in _pending.Keys)
        {
            if (_pending.TryRemove(key, out var reply))
            {
                reply.TrySetException(error);
            }
        }
    }

    private static string Key(string name, string sequenceId) => name + "|" + sequenceId;

    // Firmware versions differ in whether they send the sequence id as a string or a number.
    private static bool TryGetText(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(name, out var property))
        {
            return false;
        }

        switch (property.ValueKind)
        {
            case JsonValueKind.String:
                value = property.GetString() ?? string.Empty;
                return true;
            case JsonValueKind.Number when property.TryGetInt64(out var number):
                value = number.ToString(CultureInfo.InvariantCulture);
                return true;
            default:
                return false;
        }
    }
}

/// <summary>The printer's answer to a command.</summary>
/// <param name="Result">"success" or "fail", in any case.</param>
/// <param name="Reason">Why the printer refused, when it says.</param>
internal sealed record BambuCommandReply(string Result, string? Reason)
{
    /// <summary>Whether the printer accepted the command.</summary>
    public bool Succeeded => string.Equals(Result, "success", StringComparison.OrdinalIgnoreCase);

    /// <summary>What to tell the user when the printer refused to <paramref name="action"/>.</summary>
    /// <param name="action">What was refused, such as "start the print".</param>
    /// <param name="printError">The error the printer held when it answered, as its last report's print_error.</param>
    public string RefusalMessage(string action, long printError = 0)
    {
        // A printer holding an error, even after a finished job, refuses to start until it is cleared on the printer.
        if (Reason?.Contains("ERROR STATE", StringComparison.OrdinalIgnoreCase) == true)
        {
            var code = printError > 0 ? $" ({BambuConditions.PrintErrorCode(printError)})" : string.Empty;
            return $"The printer refused to {action}: it has an unresolved error{code}. Clear it on the printer, then try again.";
        }

        // Firmware with Bambu's authorization control takes control commands only from Bambu's own apps, unless the
        // user turned on Developer Mode, which needs LAN Only mode.
        if (Reason?.Contains("verify failed", StringComparison.OrdinalIgnoreCase) == true)
        {
            return $"The printer refused to {action}: it accepts print commands only from Bambu's own apps. To control it " +
                "from OctaGrid, turn on LAN Only mode and Developer Mode in the printer's network settings.";
        }

        return string.IsNullOrWhiteSpace(Reason) || string.Equals(Reason, Result, StringComparison.OrdinalIgnoreCase)
            ? $"The printer refused to {action}."
            : $"The printer refused to {action}: {Reason}.";
    }
}
