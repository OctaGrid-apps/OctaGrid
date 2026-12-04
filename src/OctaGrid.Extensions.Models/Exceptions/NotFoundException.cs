namespace OctaGrid.Extensions.Models.Exceptions;

/// <summary>
/// Something the request names does not exist. An agent that cannot be reached is
/// <see cref="AgentUnavailableException"/>, never this.
/// </summary>
public sealed class NotFoundException : AppException
{
    /// <summary>The problem type URI of a missing resource.</summary>
    public const string Uri = "/errors/not-found";

    /// <inheritdoc />
    public override string TypeUri => Uri;

    /// <inheritdoc />
    public override string Title => "Not Found";

    /// <summary>Creates the failure for one item, with a message that names it.</summary>
    /// <param name="entity">What kind of item, such as <c>Printer</c>.</param>
    /// <param name="key">The id or name the request used.</param>
    public NotFoundException(string entity, object key)
        : base($"{entity} with key '{key}' was not found.") { }

    /// <summary>Creates the failure with a message of its own.</summary>
    /// <param name="detail">What was not found, written for the user.</param>
    public NotFoundException(string detail) : base(detail)
    { }
}
