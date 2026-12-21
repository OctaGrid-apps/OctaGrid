using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.AgentLink.Replies;

/// <summary>The actions a printer offers now.</summary>
/// <param name="Actions">The actions, in the order the connector lists them; empty when its connector has none.</param>
public sealed record PrinterActionsReply(IReadOnlyList<PrinterActionDescriptor> Actions) : AgentReply
{
    /// <summary>True only for a complete online inventory. Missing actions may count toward expiry only then.</summary>
    public bool IsComplete { get; init; }
}
