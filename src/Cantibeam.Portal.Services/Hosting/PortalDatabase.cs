using Cantibeam.Portal.Data;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Services.Hosting;

/// <summary>The supported database servers.</summary>
public enum DatabaseProvider
{
    Sqlite,
    MySql,
    SqlServer,
}

/// <summary>Chooses the database provider and the matching migrations.</summary>
public static class PortalDatabase
{
    /// <summary>Reads the provider name from the settings; throws with the accepted names for anything else.</summary>
    public static DatabaseProvider ParseProvider(string? name) =>
        Enum.TryParse<DatabaseProvider>(name?.Trim(), ignoreCase: true, out var provider) && Enum.IsDefined(provider)
            ? provider
            : throw new InvalidOperationException($"Database:Provider '{name}' is not supported. Use Sqlite, MySql or SqlServer.");

    /// <summary>The connection string to use: the configured one, or a SQLite file in the data directory.</summary>
    public static string ConnectionString(DatabaseOptions database, PortalOptions portal)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(portal);
        if (!string.IsNullOrWhiteSpace(database.ConnectionString))
        {
            return database.ConnectionString;
        }

        return ParseProvider(database.Provider) == DatabaseProvider.Sqlite
            ? $"Data Source={Path.Combine(portal.DataPath, "portal.db")}"
            : throw new InvalidOperationException("Database:ConnectionString is required for MySql and SqlServer.");
    }

    /// <summary>Sets up <paramref name="options"/> for the provider, with its own migrations assembly.</summary>
    public static void Configure(DbContextOptionsBuilder options, DatabaseProvider provider, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        switch (provider)
        {
            case DatabaseProvider.Sqlite:
                options.UseSqlite(connectionString, o => o.MigrationsAssembly(typeof(Data.Sqlite.DesignTimeFactory).Assembly.GetName().Name));
                break;
            case DatabaseProvider.MySql:
                options.UseMySQL(connectionString, o => o.MigrationsAssembly(typeof(Data.MySql.DesignTimeFactory).Assembly.GetName().Name));

                // The provider's migration lock fails on MariaDB and some hosted servers.
                options.ReplaceService<Microsoft.EntityFrameworkCore.Migrations.IHistoryRepository, Data.MySql.PortableMySqlHistoryRepository>();

                // Its bulk deletes use a table alias MariaDB rejects; they are rewritten to a form both accept.
                options.AddInterceptors(Data.MySql.PortableDeleteInterceptor.Instance);
                break;
            case DatabaseProvider.SqlServer:
                options.UseSqlServer(connectionString, o =>
                {
                    o.MigrationsAssembly(typeof(Data.SqlServer.DesignTimeFactory).Assembly.GetName().Name);
                    o.EnableRetryOnFailure();
                });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(provider));
        }
    }

    /// <summary>Brings the database up to the latest migration; run at every start.</summary>
    public static async Task MigrateAsync(PortalDbContext db, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
    }
}
