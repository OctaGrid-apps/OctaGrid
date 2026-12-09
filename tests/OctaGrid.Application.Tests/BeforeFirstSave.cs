using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace OctaGrid.Application.Tests;

/// <summary>
/// Runs a change once, just before the first save that <paramref name="when"/> picks, as another writer that gets
/// there first: races happen on cue instead of by timing.
/// </summary>
internal sealed class BeforeFirstSave : SaveChangesInterceptor
{
    private readonly Func<Task> _change;
    private readonly Func<DbContext, bool> _when;

    public BeforeFirstSave(Func<DbContext, bool> when, Func<Task> change)
    {
        _when = when;
        _change = change;
    }

    /// <summary>Whether the change ran.</summary>
    public bool Ran { get; private set; }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (!Ran && eventData.Context is { } context && _when(context))
        {
            Ran = true;
            await _change();
        }

        return result;
    }
}
