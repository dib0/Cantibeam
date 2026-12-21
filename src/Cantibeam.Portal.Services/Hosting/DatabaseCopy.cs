using System.Reflection;
using Cantibeam.Portal.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Cantibeam.Portal.Services.Hosting;

/// <summary>One table of a copied database and the number of rows it holds.</summary>
public sealed record CopiedTable(string Name, int Rows);

/// <summary>
/// Copies everything in one portal database to another, empty one: the way to move between SQLite, MySQL and SQL
/// Server. The files and keys in the data directory are not part of a database and stay where they are, so the
/// portal must keep the same data directory after the move.
/// </summary>
public static class DatabaseCopy
{
    private const int BatchSize = 500;

    private static readonly MethodInfo CopyTable = typeof(DatabaseCopy).GetMethod(nameof(CopyTableAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo CountTable = typeof(DatabaseCopy).GetMethod(nameof(CountTableAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// Copies every table from <paramref name="from"/> to <paramref name="to"/> in one transaction, so a failure
    /// leaves the target empty. The target gets its tables first; it is refused when it already holds rows, and
    /// the source when it is not at this version's database layout. Stop the portal first: rows written during
    /// the copy may be missed, and then the copy is refused at the end.
    /// </summary>
    /// <exception cref="InvalidOperationException">The copy cannot start or did not come out complete; the message says why.</exception>
    public static async Task<IReadOnlyList<CopiedTable>> RunAsync(DbContextOptions<PortalDbContext> from, DbContextOptions<PortalDbContext> to, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        await using var source = new PortalDbContext(from, new FixedOrganisationContext(null));
        await using var target = new PortalDbContext(to, new FixedOrganisationContext(null));

        if (!await source.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The source database cannot be reached.");
        }

        if ((await source.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).Any())
        {
            throw new InvalidOperationException("The source database is from an older version. Start the portal once with it, so it is brought up to date, and try again.");
        }

        await PortalDatabase.MigrateAsync(target, cancellationToken).ConfigureAwait(false);
        var types = Tables(target.Model);
        foreach (var type in types)
        {
            if (await CountAsync(target, type, cancellationToken).ConfigureAwait(false) > 0)
            {
                throw new InvalidOperationException($"The target database already holds data (table {type.GetTableName()}). Copy to an empty database.");
            }
        }

        // The tables refer to each other in circles (a user to an organisation, a schedule to a user), so the
        // target does not check the references while the rows come in. The source did, and all of it is copied.
        var (off, on) = ReferenceChecks(target.Database.ProviderName);
        var copied = new List<CopiedTable>();
        await target.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            copied.Clear();
            target.ChangeTracker.Clear();
            await target.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await target.Database.ExecuteSqlRawAsync(off, cancellationToken).ConfigureAwait(false);
            try
            {
                var transaction = await target.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    foreach (var type in types)
                    {
                        var rows = await ((Task<int>)CopyTable.MakeGenericMethod(type.ClrType).Invoke(null, [source, target, type, cancellationToken])!).ConfigureAwait(false);
                        copied.Add(new CopiedTable(type.GetTableName()!, rows));
                    }

                    // Checked before the commit: a row missed (the portal was still running) undoes the copy.
                    foreach (var (type, table) in types.Zip(copied))
                    {
                        var now = await CountAsync(source, type, cancellationToken).ConfigureAwait(false);
                        var there = await CountAsync(target, type, cancellationToken).ConfigureAwait(false);
                        if (now != table.Rows || there != table.Rows)
                        {
                            throw new InvalidOperationException($"Table {table.Name} changed during the copy ({table.Rows} rows read, {now} in the source now, {there} in the target). Stop the portal and try again; the target was left empty.");
                        }
                    }

                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                await target.Database.ExecuteSqlRawAsync(on, CancellationToken.None).ConfigureAwait(false);
                await target.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
        return copied;
    }

    /// <summary>The statements that switch the checking of references between tables off and on again.</summary>
    internal static (string Off, string On) ReferenceChecks(string? providerName) => providerName switch
    {
        "Microsoft.EntityFrameworkCore.Sqlite" => ("PRAGMA foreign_keys = OFF;", "PRAGMA foreign_keys = ON;"),
        "MySql.EntityFrameworkCore" => ("SET FOREIGN_KEY_CHECKS = 0;", "SET FOREIGN_KEY_CHECKS = 1;"),
        "Microsoft.EntityFrameworkCore.SqlServer" => (
            "EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL';",
            "EXEC sp_MSforeachtable 'ALTER TABLE ? WITH CHECK CHECK CONSTRAINT ALL';"),
        _ => throw new InvalidOperationException($"Database provider '{providerName}' is not supported."),
    };

    private static List<IEntityType> Tables(IModel model) =>
        [.. model.GetEntityTypes().Where(t => !t.HasSharedClrType && !t.IsOwned() && t.GetTableName() is not null).OrderBy(t => t.GetTableName(), StringComparer.Ordinal)];

    private static Task<int> CountAsync(PortalDbContext db, IEntityType type, CancellationToken cancellationToken) =>
        (Task<int>)CountTable.MakeGenericMethod(type.ClrType).Invoke(null, [db, cancellationToken])!;

    private static Task<int> CountTableAsync<T>(PortalDbContext db, CancellationToken cancellationToken)
        where T : class => db.Set<T>().IgnoreQueryFilters().CountAsync(cancellationToken);

    private static async Task<int> CopyTableAsync<T>(PortalDbContext source, PortalDbContext target, IEntityType type, CancellationToken cancellationToken)
        where T : class
    {
        // A number the database hands out itself (the claims of ASP.NET Core Identity) is handed out again by the
        // target; nothing refers to those rows by it. Every other key is copied as it is.
        var counter = type.FindPrimaryKey()?.Properties is [{ ValueGenerated: ValueGenerated.OnAdd, PropertyInfo: { } property }]
                      && (property.PropertyType == typeof(int) || property.PropertyType == typeof(long))
            ? property
            : null;

        var rows = 0;
        var batch = new List<T>(BatchSize);
        await foreach (var row in source.Set<T>().IgnoreQueryFilters().AsNoTracking().AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            counter?.SetValue(row, Activator.CreateInstance(counter.PropertyType));
            batch.Add(row);
            rows++;
            if (batch.Count == BatchSize)
            {
                await SaveAsync(target, batch, cancellationToken).ConfigureAwait(false);
            }
        }

        await SaveAsync(target, batch, cancellationToken).ConfigureAwait(false);
        return rows;
    }

    private static async Task SaveAsync<T>(PortalDbContext target, List<T> batch, CancellationToken cancellationToken)
        where T : class
    {
        if (batch.Count > 0)
        {
            target.Set<T>().AddRange(batch);
            await target.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            target.ChangeTracker.Clear();
            batch.Clear();
        }
    }
}
