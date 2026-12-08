using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace OctaGrid.Data.Sqlite;

/// <summary>Registers and prepares <see cref="OctaGridContext"/> on SQLite.</summary>
public static class OctaGridSqlite
{
    /// <summary>The assembly that holds the SQLite migrations.</summary>
    internal static readonly string MigrationsAssembly = typeof(OctaGridSqlite).Assembly.GetName().Name!;

    /// <summary>Registers <see cref="OctaGridContext"/> (scoped) on a SQLite file.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="databasePath">
    /// Returns the path of the database file. It is called when the first context is created, not during
    /// registration, so registering touches no files.
    /// </param>
    public static IServiceCollection AddOctaGridSqlite(this IServiceCollection services, Func<string> databasePath)
    {
        ArgumentNullException.ThrowIfNull(databasePath);

        return services.AddDbContext<OctaGridContext>(options =>
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath(),
                Pooling = true,
                DefaultTimeout = 30
            }.ToString();

            options.UseOctaGridSqlite(new SqliteConnection(connectionString), contextOwnsConnection: true);
        });
    }

    /// <summary>
    /// Configures <see cref="OctaGridContext"/> for SQLite with the model the migrations were made from. Every
    /// context on SQLite is configured through here, so tests run on the same model as the app.
    /// </summary>
    /// <param name="options">The options to configure.</param>
    /// <param name="connection">The open or closed SQLite connection.</param>
    /// <param name="contextOwnsConnection">
    /// True to dispose the connection with the context; false (the default) leaves it to the caller, as for an
    /// in-memory database that lives as long as its connection stays open.
    /// </param>
    public static TBuilder UseOctaGridSqlite<TBuilder>(this TBuilder options, DbConnection connection, bool contextOwnsConnection = false)
        where TBuilder : DbContextOptionsBuilder
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(connection);

        options
            .UseSqlite(connection, contextOwnsConnection, b => b.MigrationsAssembly(MigrationsAssembly))
            .ReplaceService<IModelCustomizer, UtcTicksModelCustomizer>();
        return options;
    }

    /// <summary>Applies the pending migrations and the pragmas the app runs SQLite with.</summary>
    public static async Task MigrateSqliteAsync(this OctaGridContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        await context.Database.MigrateAsync(cancellationToken);

        // SQLite-only settings, which is why raw SQL is acceptable here and nowhere in the services.
        await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA temp_store=MEMORY;", cancellationToken);
    }
}
