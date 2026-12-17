namespace OctaGrid.Extensions.Models.Exceptions;

/// <summary>
/// A printer action cannot run in the state the printer is in now, for example because a print started between the
/// click and the command. Trying again once the printer is in one of the action's states can succeed. A server maps it to
/// <c>409 Conflict</c>.
/// </summary>
public sealed class ActionUnavailableException : AppException
{
    /// <summary>The problem type URI of an action that cannot run now.</summary>
    public const string Uri = "/errors/action-unavailable";

    /// <inheritdoc />
    public override string TypeUri => Uri;

    /// <inheritdoc />
    public override string Title => "Action Unavailable";

    /// <summary>Creates the failure.</summary>
    /// <param name="detail">Why the action cannot run now, written for the user.</param>
    public ActionUnavailableException(string detail) : base(detail) { }
}
