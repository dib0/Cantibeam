using System.Data.Common;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;
using MySql.EntityFrameworkCore.Extensions;

namespace Cantibeam.Portal.Data.MySql;

/// <summary>
/// The MySQL provider's migration history, with a migration lock that also works on MariaDB and hosted servers.
/// The provider locks with <c>GET_LOCK(name, -1)</c> (wait forever), which some servers do not accept: they answer
/// NULL and the provider crashes casting it ("Unable to cast DBNull to Int64"). This lock waits a fixed time, and
/// when the server still answers NULL it migrates without a lock and logs a warning, as a single portal needs none.
/// Everything else goes to the provider's own history repository (an internal class, so it is wrapped, not derived).
/// </summary>
public sealed class PortableMySqlHistoryRepository : IHistoryRepository
{
    /// <summary>The lock name; the same one the provider uses, so mixed versions still exclude each other.</summary>
    public const string LockName = "__EFMigrationsLock";

    /// <summary>How long a second portal starting at the same time waits for the first one's migrations.</summary>
    public const int LockTimeoutSeconds = 600;

    private const string InnerTypeName = "MySql.EntityFrameworkCore.Migrations.Internal.MySQLHistoryRepository";

    private static readonly Action<ILogger, Exception?> NoLock = LoggerMessage.Define(
        LogLevel.Warning,
        new EventId(1, "MigrationLockUnavailable"),
        "The database server did not give the migration lock (GET_LOCK answered NULL); migrating without it. Start one portal instance at a time when updating.");

    private readonly IHistoryRepository _inner;
    private readonly HistoryRepositoryDependencies _dependencies;

    public PortableMySqlHistoryRepository(HistoryRepositoryDependencies dependencies)
    {
        _dependencies = dependencies ?? throw new ArgumentNullException(nameof(dependencies));
        var innerType = typeof(MySQLServiceCollectionExtensions).Assembly.GetType(InnerTypeName, throwOnError: true)!;
        _inner = (IHistoryRepository)Activator.CreateInstance(innerType, dependencies)!;
    }

    public LockReleaseBehavior LockReleaseBehavior => _inner.LockReleaseBehavior;

    public IMigrationsDatabaseLock AcquireDatabaseLock()
    {
        using var command = LockCommand();
        return Lock(command.ExecuteScalar());
    }

    public async Task<IMigrationsDatabaseLock> AcquireDatabaseLockAsync(CancellationToken cancellationToken = default)
    {
        var command = LockCommand();
        await using (command.ConfigureAwait(false))
        {
            return Lock(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }
    }

    /// <summary>
    /// What a GET_LOCK answer means: 1 is the lock, 0 is another portal still migrating after the wait (an error),
    /// NULL is a server that cannot lock (go on without one).
    /// </summary>
    public static bool IsLocked(object? answer) => answer switch
    {
        null or DBNull => false,
        _ when Convert.ToInt64(answer, System.Globalization.CultureInfo.InvariantCulture) == 1 => true,
        _ => throw new TimeoutException(
            $"Another portal instance kept the database migration lock for more than {LockTimeoutSeconds} seconds."),
    };

    private DbCommand LockCommand()
    {
        var command = _dependencies.Connection.DbConnection.CreateCommand();
        command.CommandText = $"SELECT GET_LOCK('{LockName}', {LockTimeoutSeconds});";
        command.CommandTimeout = LockTimeoutSeconds + 30;
        return command;
    }

    private DatabaseLock Lock(object? answer)
    {
        var locked = IsLocked(answer);
        if (!locked)
        {
            NoLock(_dependencies.MigrationsLogger.Logger, null);
        }

        return new DatabaseLock(this, locked);
    }

    public bool Exists() => _inner.Exists();

    public Task<bool> ExistsAsync(CancellationToken cancellationToken = default) => _inner.ExistsAsync(cancellationToken);

    public void Create() => _inner.Create();

    public Task CreateAsync(CancellationToken cancellationToken = default) => _inner.CreateAsync(cancellationToken);

    public bool CreateIfNotExists() => _inner.CreateIfNotExists();

    public Task<bool> CreateIfNotExistsAsync(CancellationToken cancellationToken = default) => _inner.CreateIfNotExistsAsync(cancellationToken);

    public IReadOnlyList<HistoryRow> GetAppliedMigrations() => _inner.GetAppliedMigrations();

    public Task<IReadOnlyList<HistoryRow>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default) =>
        _inner.GetAppliedMigrationsAsync(cancellationToken);

    public string GetCreateScript() => _inner.GetCreateScript();

    public string GetCreateIfNotExistsScript() => _inner.GetCreateIfNotExistsScript();

    public string GetInsertScript(HistoryRow row) => _inner.GetInsertScript(row);

    public string GetDeleteScript(string migrationId) => _inner.GetDeleteScript(migrationId);

    public string GetBeginIfNotExistsScript(string migrationId) => _inner.GetBeginIfNotExistsScript(migrationId);

    public string GetBeginIfExistsScript(string migrationId) => _inner.GetBeginIfExistsScript(migrationId);

    public string GetEndIfScript() => _inner.GetEndIfScript();

    private sealed class DatabaseLock(PortableMySqlHistoryRepository repository, bool locked) : IMigrationsDatabaseLock
    {
        private bool _released = !locked;

        public IHistoryRepository HistoryRepository => repository;

        // A named lock belongs to the connection: after it was opened again the lock is gone and is taken again.
        public IMigrationsDatabaseLock ReacquireIfNeeded(bool connectionReopened, bool? transactionRestarted) =>
            connectionReopened && locked ? repository.AcquireDatabaseLock() : this;

        public async Task<IMigrationsDatabaseLock> ReacquireIfNeededAsync(
            bool connectionReopened, bool? transactionRestarted, CancellationToken cancellationToken = default) =>
            connectionReopened && locked ? await repository.AcquireDatabaseLockAsync(cancellationToken).ConfigureAwait(false) : this;

        public void Dispose()
        {
            if (_released)
            {
                return;
            }

            _released = true;
            using var command = ReleaseCommand();
            command.ExecuteScalar();
        }

        public async ValueTask DisposeAsync()
        {
            if (_released)
            {
                return;
            }

            _released = true;
            var command = ReleaseCommand();
            await using (command.ConfigureAwait(false))
            {
                await command.ExecuteScalarAsync().ConfigureAwait(false);
            }
        }

        private DbCommand ReleaseCommand()
        {
            var command = repository._dependencies.Connection.DbConnection.CreateCommand();
            command.CommandText = $"SELECT RELEASE_LOCK('{LockName}');";
            return command;
        }
    }
}
