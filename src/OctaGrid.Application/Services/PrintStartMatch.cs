using OctaGrid.Data.Models;

namespace OctaGrid.Application.Services;

/// <summary>
/// The start command a reported print was first matched to, kept while recording the report is tried again. A newer
/// start of the same file can replace it between two tries; that one belongs to the next print, not to this one.
/// </summary>
public sealed class PrintStartMatch
{
    private bool _decided;
    private (Guid Id, long Version)? _start;

    /// <summary>Whether the job may take <paramref name="start"/>: the first call decides which one it is, if any.</summary>
    /// <param name="start">The start that fits the job now, or null when none does.</param>
    internal bool Allows(PrintStart? start)
    {
        (Guid Id, long Version)? found = start is null ? null : (start.Id, start.Version);
        if (!_decided)
        {
            _decided = true;
            _start = found;
        }

        return found is not null && found == _start;
    }
}
