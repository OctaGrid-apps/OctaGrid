namespace OctaGrid.Extensions.Models.Exceptions;

/// <summary>The confirmed action or target changed, or its revision cannot be verified. Refresh and ask again.</summary>
public sealed class ActionChangedException : AppException
{
    /// <summary>The problem type for a refused confirmation.</summary>
    public const string Uri = "/errors/action-changed";

    /// <inheritdoc />
    public override string TypeUri => Uri;

    /// <inheritdoc />
    public override string Title => "Action Changed";

    /// <summary>Creates the refusal before any command was sent.</summary>
    /// <param name="detail">What changed and how to review the action again.</param>
    public ActionChangedException(string detail) : base(detail) { }
}
