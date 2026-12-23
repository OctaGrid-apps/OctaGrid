using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>
/// Trusts what a printer identifies itself with now, such as a new certificate, so the agent connects to it again. The
/// agent refuses an identity the printer does not wait for.
/// </summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="Identity">The <see cref="OctaGrid.Extensions.Models.PrinterCondition.IdentityToTrust"/> the user was shown.</param>
public sealed record TrustPrinterIdentityRequest(Guid PrinterId, string Identity) : AgentRequest<AgentAck>;
