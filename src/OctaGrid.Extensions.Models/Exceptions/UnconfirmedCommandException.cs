namespace OctaGrid.Extensions.Models.Exceptions;

/// <summary>
/// A command was sent to a printer, but the printer did not answer in time, so it is not known whether it took it. Sending
/// it again may run it twice. A server maps it to <c>504 Gateway Timeout</c>.
/// </summary>
public sealed class UnconfirmedCommandException : AppException
{
    /// <summary>The problem type URI of a command the printer did not confirm.</summary>
    public const string Uri = "/errors/unconfirmed-command";

    /// <inheritdoc />
    public override string TypeUri => Uri;

    /// <inheritdoc />
    public override string Title => "Unconfirmed Command";

    /// <summary>Creates the failure.</summary>
    /// <param name="detail">What is not known and what to check, written for the user.</param>
    public UnconfirmedCommandException(string detail) : base(detail) { }
}
