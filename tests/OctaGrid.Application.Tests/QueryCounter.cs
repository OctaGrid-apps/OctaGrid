using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace OctaGrid.Application.Tests;

/// <summary>Counts the queries a context sends to the database.</summary>
internal sealed class QueryCounter : DbCommandInterceptor
{
    public int Count { get; private set; }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Count++;
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }
}
