namespace OctaGrid.Extensions.Models.Exceptions;

/// <summary>
/// The user could not be identified, or is not a member of the workspace at all. Different from
/// <see cref="ForbiddenException"/>, which means the user is known but may not do this.
/// </summary>
public sealed class AuthenticationException : AppException
{
    /// <summary>The problem type URI of an authentication failure.</summary>
    public const string Uri = "/errors/authentication";

    /// <inheritdoc />
    public override string TypeUri => Uri;

    /// <inheritdoc />
    public override string Title => "Authentication Failed";

    /// <summary>Creates the failure.</summary>
    /// <param name="detail">
    /// What to tell the user. Keep it generic: never reveal whether the email or the password was wrong.
    /// </param>
    public AuthenticationException(string detail = "Invalid email or password.") : base(detail) { }
}
