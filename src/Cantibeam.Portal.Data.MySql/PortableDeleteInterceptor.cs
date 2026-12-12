using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Cantibeam.Portal.Data.MySql;

/// <summary>
/// Makes the MySQL provider's bulk deletes (<c>ExecuteDeleteAsync</c>) run on MariaDB too. The provider writes
/// <c>DELETE FROM `T` AS `a` WHERE ...</c>, a table alias in a single-table DELETE, which MySQL accepts and MariaDB
/// rejects as a syntax error. The same delete written as <c>DELETE `a` FROM `T` AS `a` WHERE ...</c> means exactly
/// the same and works on both, so every such statement is rewritten before it is sent.
/// </summary>
public sealed partial class PortableDeleteInterceptor : DbCommandInterceptor
{
    /// <summary>The one instance; it keeps no state.</summary>
    public static PortableDeleteInterceptor Instance { get; } = new();

    // `name` with `` for a backtick inside it, optionally schema-qualified.
    [GeneratedRegex(@"^(\s*)DELETE\s+FROM\s+((?:`(?:[^`]|``)+`\.)?`(?:[^`]|``)+`)\s+AS\s+(`(?:[^`]|``)+`)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex AliasedDelete();

    /// <summary>The statement with every aliased single-table DELETE in the multi-table form; other SQL unchanged.</summary>
    public static string Rewrite(string sql) =>
        string.IsNullOrEmpty(sql) ? sql : AliasedDelete().Replace(sql, "$1DELETE $3 FROM $2 AS $3");

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Apply(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Apply(command);
        return ValueTask.FromResult(result);
    }

    private static void Apply(DbCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        command.CommandText = Rewrite(command.CommandText);
    }
}
