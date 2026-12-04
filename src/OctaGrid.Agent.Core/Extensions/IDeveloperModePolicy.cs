namespace OctaGrid.Agent.Core.Extensions;

/// <summary>
/// Whether this agent may load code from a developer folder. The agent's host decides, never a request that came over
/// the link, so a client that offers the option anyway still loads nothing.
/// </summary>
public interface IDeveloperModePolicy
{
    /// <summary>Read every time developer extensions are about to be loaded, so a change applies without a restart.</summary>
    bool IsDeveloperModeAllowed { get; }
}
