namespace OctaGrid.Extensions.Models.Exceptions;

/// <summary>
/// An upload would replace a file on the printer, and the request did not say to overwrite it. Nothing was changed;
/// sending the file again with the user's consent replaces it. A server maps it to <c>409 Conflict</c>.
/// </summary>
public sealed class FileExistsException : AppException
{
    /// <summary>The problem type URI of a file that already exists.</summary>
    public const string Uri = "/errors/file-exists";

    /// <inheritdoc />
    public override string TypeUri => Uri;

    /// <inheritdoc />
    public override string Title => "File exists";

    /// <summary>Creates the error with a user-facing <paramref name="detail"/>.</summary>
    public FileExistsException(string detail)
        : base(detail) { }

    /// <summary>Creates the error for one file, with a message that names it.</summary>
    /// <param name="fileName">The name of the file on the printer, which can differ from the uploaded one.</param>
    public static FileExistsException Named(string fileName) => new($"The printer already has a file named \"{fileName}\".");
}
