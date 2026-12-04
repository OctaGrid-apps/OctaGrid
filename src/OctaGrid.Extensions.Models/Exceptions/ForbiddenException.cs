namespace OctaGrid.Extensions.Models.Exceptions;

/// <summary>
/// The user is known and is a member of the workspace, but may not do this there. Different from
/// <see cref="AuthenticationException"/>, which means the user is not known or not a member at all.
/// </summary>
public sealed class ForbiddenException : AppException
{
    /// <summary>The problem type URI of a forbidden action.</summary>
    public const string Uri = "/errors/forbidden";

    /// <inheritdoc />
    public override string TypeUri => Uri;

    /// <inheritdoc />
    public override string Title => "Forbidden";

    /// <summary>Creates the failure.</summary>
    /// <param name="detail">What the user may not do, written for the user.</param>
    public ForbiddenException(string detail = "You do not have permission to do this.") : base(detail) { }
}
