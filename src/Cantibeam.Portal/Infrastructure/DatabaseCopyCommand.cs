using Cantibeam.Portal.Data;
using Cantibeam.Portal.Services.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Infrastructure;

/// <summary>
/// The <c>copy-database</c> command: moves the portal's data to another database (for example from SQLite to
/// MySQL, or back), instead of starting the web site. See <see cref="DatabaseCopy"/>.
/// </summary>
public static class DatabaseCopyCommand
{
    public const string Name = "copy-database";

    public const string Usage =
        """
        Usage: Cantibeam.Portal copy-database --to <Sqlite|MySql|SqlServer> [--to-connection "<connection string>"]
                                              [--from <Sqlite|MySql|SqlServer>] [--from-connection "<connection string>"]

        Copies everything in the portal's database to another, empty database. Stop the portal first.
        Without --from, the source is the database the portal is set up for (Database__Provider and
        Database__ConnectionString). Sqlite without a connection string is portal.db in the data folder.
        The files and keys in the data folder are not copied: keep using the same data folder afterwards.
        """;

    /// <summary>True when the command line asks for this command instead of the web site.</summary>
    public static bool Matches(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return args.Length > 0 && string.Equals(args[0], Name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Runs the command; <paramref name="args"/> start with its name. Returns the exit code: 0 when copied, 1
    /// when the copy was refused or failed, 2 for a command line that is not understood.
    /// </summary>
    public static async Task<int> RunAsync(string[] args, IConfiguration configuration, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);
        var given = Parse(args.AsSpan(1));
        if (given is null || !given.TryGetValue("--to", out var toProvider))
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 2;
        }

        try
        {
            var portal = configuration.GetSection(PortalOptions.Section).Get<PortalOptions>() ?? new PortalOptions();
            var configured = configuration.GetSection(DatabaseOptions.Section).Get<DatabaseOptions>() ?? new DatabaseOptions();
            var from = given.TryGetValue("--from", out var fromProvider) || given.ContainsKey("--from-connection")
                ? new DatabaseOptions { Provider = fromProvider ?? configured.Provider, ConnectionString = given.GetValueOrDefault("--from-connection", string.Empty) }
                : configured;
            var to = new DatabaseOptions { Provider = toProvider, ConnectionString = given.GetValueOrDefault("--to-connection", string.Empty) };

            var (source, sourceProvider, sourceConnection) = Options(from, portal);
            var (target, targetProvider, targetConnection) = Options(to, portal);
            if (sourceProvider == targetProvider && string.Equals(sourceConnection, targetConnection, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The source and the target are the same database.");
            }

            await output.WriteLineAsync($"Copying the {sourceProvider} database to {targetProvider}...").ConfigureAwait(false);
            var tables = await DatabaseCopy.RunAsync(source, target, cancellationToken).ConfigureAwait(false);
            foreach (var table in tables.Where(t => t.Rows > 0))
            {
                await output.WriteLineAsync($"  {table.Name}: {table.Rows}").ConfigureAwait(false);
            }

            await output.WriteLineAsync($"Done: {tables.Sum(t => t.Rows)} rows in {tables.Count} tables. Set Database__Provider={targetProvider} (and Database__ConnectionString) and start the portal with the same data folder.").ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException or DbUpdateException or TimeoutException)
        {
            // The message only: these are answers for whoever runs the command (a wrong name, a server that
            // cannot be reached, a target that is not empty).
            await output.WriteLineAsync("Not copied: " + ex.GetBaseException().Message).ConfigureAwait(false);
            return 1;
        }
    }

    private static (DbContextOptions<PortalDbContext> Options, DatabaseProvider Provider, string ConnectionString) Options(DatabaseOptions database, PortalOptions portal)
    {
        var provider = PortalDatabase.ParseProvider(database.Provider);
        var connectionString = PortalDatabase.ConnectionString(database, portal);
        var options = new DbContextOptionsBuilder<PortalDbContext>();
        PortalDatabase.Configure(options, provider, connectionString);
        return (options.Options, provider, connectionString);
    }

    // "--name value" pairs; null for anything else (an unknown name, a name twice, a name without its value).
    private static Dictionary<string, string>? Parse(ReadOnlySpan<string> args)
    {
        string[] names = ["--to", "--to-connection", "--from", "--from-connection"];
        var given = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i += 2)
        {
            if (!names.Contains(args[i], StringComparer.OrdinalIgnoreCase) || i + 1 >= args.Length || !given.TryAdd(args[i], args[i + 1]))
            {
                return null;
            }
        }

        return given;
    }
}
