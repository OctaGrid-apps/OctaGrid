namespace OctaGrid.Extensions.Models.Exceptions;

/// <summary>
/// The printer's camera sends no pictures, for example because it cannot be reached.
/// The detail is the user-facing reason. A server maps it to <c>409 Conflict</c>.
/// </summary>
public sealed class CameraUnavailableException : AppException
{
    /// <summary>The problem type URI of an unavailable camera.</summary>
    public const string Uri = "/errors/camera-unavailable";

    /// <inheritdoc />
    public override string TypeUri => Uri;

    /// <inheritdoc />
    public override string Title => "Camera unavailable";

    /// <summary>Creates the error with a user-facing <paramref name="detail"/>.</summary>
    public CameraUnavailableException(string detail)
        : base(detail) { }
}
