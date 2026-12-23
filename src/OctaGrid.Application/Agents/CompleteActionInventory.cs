using OctaGrid.Data.Models;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Agents;

/// <summary>
/// Reads which actions a printer offers now, to tell an action that is gone from one that is only not listed: a printer
/// that is off or still reading its macros lists fewer actions than it has.
/// </summary>
internal static class CompleteActionInventory
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The ids of the actions the agent lists, or null when the list is not a complete one of an online printer.</summary>
    /// <exception cref="TimeoutException">The agent did not answer in time.</exception>
    public static async Task<HashSet<string>?> ReadAsync(
        IAgentLink link, TimeProvider time, Guid agentId, Guid printerId, CancellationToken cancellationToken)
    {
        using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            // WaitAsync ends the wait even when an extension ignores the token.
            var reply = await link.SendAsync(agentId, new GetPrinterActionsRequest(printerId), readTimeout.Token)
                .WaitAsync(ReadTimeout, time, cancellationToken);
            return reply.IsComplete && reply.Actions.Count <= PrinterActionOverrideRules.MaxOrder
                && reply.Actions.All(a => PrinterActionOverrideRules.IsActionId(a.Id))
                ? reply.Actions.Select(a => a.Id).ToHashSet(StringComparer.Ordinal)
                : null;
        }
        catch (TimeoutException)
        {
            readTimeout.Cancel();
            throw;
        }
    }

    /// <summary>Every action id the printer offers: the listed ones and the ones users wrote, which exist as long as they are saved.</summary>
    public static HashSet<string> WithUserActions(IReadOnlySet<string> listed, Printer printer) =>
        listed.Concat(printer.UserActions.Select(a => UserPrinterActionRules.ActionIdOf(a.Id))).ToHashSet(StringComparer.Ordinal);
}
