namespace OctaGrid.Extensions.Models.Exceptions;

/// <summary>
/// A connected agent did not answer a request in time, so it is not known whether it did what was asked. Different from
/// <see cref="AgentUnavailableException"/>, which means the request never reached the agent, and from
/// <see cref="UnconfirmedCommandException"/>, which is used for commands that must not be repeated without checking the
/// printer. A server maps it to <c>504 Gateway Timeout</c>.
/// </summary>
public sealed class AgentTimeoutException : AppException
{
    /// <summary>The problem type URI of an agent that did not answer in time.</summary>
    public const string Uri = "/errors/agent-timeout";

    /// <summary>Creates the error for an agent, with what the user can do about it.</summary>
    /// <param name="agentId">The agent that did not answer.</param>
    /// <param name="detail">What is not known and what to do, written for the user.</param>
    public AgentTimeoutException(Guid agentId, string detail)
        : base(detail)
    {
        AgentId = agentId;
    }

    /// <summary>The agent that did not answer.</summary>
    public Guid AgentId { get; }

    /// <inheritdoc />
    public override string TypeUri => Uri;

    /// <inheritdoc />
    public override string Title => "Agent Timeout";
}
