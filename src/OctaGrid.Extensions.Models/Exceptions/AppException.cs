namespace OctaGrid.Extensions.Models.Exceptions;

/// <summary>
/// An expected failure the user should see, as opposed to a bug. Each kind has a stable problem type and title, so a
/// server can turn it into an RFC 9457 <c>application/problem+json</c> response and a client can show the message.
/// </summary>
public abstract class AppException : Exception
{
    /// <summary>The problem type URI of this kind of failure, such as <c>/errors/not-found</c>. Never changes.</summary>
    public abstract string TypeUri { get; }

    /// <summary>A short, fixed summary of this kind of failure, the same for every occurrence.</summary>
    public abstract string Title { get; }

    /// <summary>Creates the failure with what went wrong this time.</summary>
    /// <param name="detail">What went wrong, written for the user. Becomes <see cref="Exception.Message"/>.</param>
    protected AppException(string detail) : base(detail)
    { }

    /// <summary>Creates the failure with what went wrong this time and what caused it.</summary>
    /// <param name="detail">What went wrong, written for the user. Becomes <see cref="Exception.Message"/>.</param>
    /// <param name="innerException">The exception that caused it, kept for logs.</param>
    protected AppException(string detail, Exception innerException) : base(detail, innerException)
    { }
}
