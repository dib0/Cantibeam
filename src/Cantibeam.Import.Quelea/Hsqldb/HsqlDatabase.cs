using System.Globalization;
using System.Text;

namespace Cantibeam.Import.Quelea.Hsqldb;

internal sealed class HsqlTable(string name, IReadOnlyList<string> columns)
{
    public string Name { get; } = name;
    public IReadOnlyList<string> Columns { get; } = columns;
    public List<HsqlValue[]> Rows { get; } = [];

    public int IndexOf(string column)
    {
        for (var i = 0; i < Columns.Count; i++)
        {
            if (string.Equals(Columns[i], column, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    public HsqlValue Get(HsqlValue[] row, string column)
    {
        var i = IndexOf(column);
        return i >= 0 && i < row.Length ? row[i] : HsqlValue.Null;
    }
}

/// <summary>
/// Reconstructs the MEMORY tables of an HSQLDB 2.x file database from its .script snapshot,
/// replaying committed statements from the .log, and reads BLOBs from the .lobs file.
/// This avoids needing Java or Quelea itself to migrate data.
/// </summary>
internal sealed class HsqlDatabase
{
    private readonly Dictionary<string, HsqlTable> _tables = new(StringComparer.OrdinalIgnoreCase);
    private string _schema = "PUBLIC";
    private int _lobBlockSize = 32 * 1024;
    private string? _lobsPath;

    public List<string> Warnings { get; } = [];

    public IReadOnlyDictionary<string, HsqlTable> Tables => _tables;

    /// <summary>Opens database files given the base path without extension (e.g. .../database_new/database_new).</summary>
    public static async Task<HsqlDatabase> LoadAsync(string basePath, CancellationToken cancellationToken = default)
    {
        var db = new HsqlDatabase();
        var script = basePath + ".script";
        if (!File.Exists(script))
        {
            // A database that was never checkpointed may only have a .log.
            if (!File.Exists(basePath + ".log"))
            {
                throw new FileNotFoundException("No HSQLDB .script or .log file found.", script);
            }
        }
        else
        {
            await db.ApplyFileAsync(script, isLog: false, cancellationToken).ConfigureAwait(false);
        }

        if (File.Exists(basePath + ".log"))
        {
            await db.ApplyFileAsync(basePath + ".log", isLog: true, cancellationToken).ConfigureAwait(false);
        }

        if (File.Exists(basePath + ".lobs"))
        {
            db._lobsPath = basePath + ".lobs";
        }

        return db;
    }

    public HsqlTable? Table(string name) =>
        _tables.TryGetValue(name.Contains('.', StringComparison.Ordinal) ? name : "PUBLIC." + name, out var t) ? t : null;

    /// <summary>Reads a BLOB/CLOB by its lob id from the .lobs file.</summary>
    public async Task<byte[]?> ReadLobAsync(long lobId, CancellationToken cancellationToken = default)
    {
        var ids = Table("SYSTEM_LOBS.LOB_IDS");
        var lobs = Table("SYSTEM_LOBS.LOBS");
        if (_lobsPath is null || ids is null || lobs is null)
        {
            return null;
        }

        var idRow = ids.Rows.FirstOrDefault(r => ids.Get(r, "LOB_ID").AsLong() == lobId);
        var length = idRow is null ? null : ids.Get(idRow, "LOB_LENGTH").AsLong();
        if (length is null or < 0 or > 64 * 1024 * 1024)
        {
            return null;
        }

        var parts = lobs.Rows
            .Where(r => lobs.Get(r, "LOB_ID").AsLong() == lobId)
            .Select(r => (Addr: lobs.Get(r, "BLOCK_ADDR").AsLong() ?? 0, Count: lobs.Get(r, "BLOCK_COUNT").AsLong() ?? 0, Offset: lobs.Get(r, "BLOCK_OFFSET").AsLong() ?? 0))
            .OrderBy(p => p.Offset)
            .ToList();
        var result = new byte[length.Value];
        await using var file = new FileStream(_lobsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true);
        foreach (var (addr, count, offset) in parts)
        {
            var destination = offset * _lobBlockSize;
            if (destination >= result.Length)
            {
                continue;
            }

            var bytes = (int)Math.Min(count * _lobBlockSize, result.Length - destination);
            file.Position = addr * _lobBlockSize;
            await file.ReadExactlyAsync(result.AsMemory((int)destination, bytes), cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private async Task ApplyFileAsync(string path, bool isLog, CancellationToken cancellationToken)
    {
        // Quelea may still be running; share the file rather than demanding exclusive access.
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, useAsync: true);
        using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        var pending = new Dictionary<string, List<(string Schema, string Sql)>>(StringComparer.Ordinal);
        var session = "0";
        var sessionSchemas = new Dictionary<string, string>(StringComparer.Ordinal);
        var lineNo = 0;
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            lineNo++;
            if (line.Length == 0)
            {
                continue;
            }

            if (isLog && line.StartsWith("/*C", StringComparison.Ordinal))
            {
                var end = line.IndexOf("*/", StringComparison.Ordinal);
                if (end > 0)
                {
                    sessionSchemas[session] = _schema;
                    session = line[3..end];
                    line = line[(end + 2)..];
                    _schema = sessionSchemas.GetValueOrDefault(session, "PUBLIC");
                }
            }

            try
            {
                if (!isLog)
                {
                    Apply(line);
                    continue;
                }

                // In the log, row changes take effect only when their session commits.
                var upper = line.TrimStart();
                if (upper.StartsWith("COMMIT", StringComparison.OrdinalIgnoreCase))
                {
                    if (pending.Remove(session, out var statements))
                    {
                        foreach (var (schema, sql) in statements)
                        {
                            var saved = _schema;
                            _schema = schema;
                            Apply(sql);
                            _schema = saved;
                        }
                    }
                }
                else if (upper.StartsWith("ROLLBACK", StringComparison.OrdinalIgnoreCase))
                {
                    pending.Remove(session);
                }
                else if (upper.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase) || upper.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase))
                {
                    if (!pending.TryGetValue(session, out var list))
                    {
                        pending[session] = list = [];
                    }

                    list.Add((_schema, line));
                }
                else
                {
                    Apply(line);
                }
            }
            catch (FormatException ex)
            {
                if (Warnings.Count < 50)
                {
                    Warnings.Add($"{Path.GetFileName(path)} line {lineNo}: {ex.Message}");
                }
            }
        }
    }

    private void Apply(string sql)
    {
        var lexer = new HsqlLexer(sql);
        if (lexer.TryKeyword("INSERT"))
        {
            if (!lexer.TryKeyword("INTO"))
            {
                return;
            }

            var table = FindTable(lexer.ReadIdentifier());
            if (table is null || !lexer.TryKeyword("VALUES"))
            {
                return;
            }

            lexer.Expect('(');
            var values = new List<HsqlValue>(table.Columns.Count);
            if (!lexer.TryConsume(')'))
            {
                do
                {
                    values.Add(lexer.ReadValue());
                }
                while (lexer.TryConsume(','));
                lexer.Expect(')');
            }

            table.Rows.Add([.. values]);
        }
        else if (lexer.TryKeyword("DELETE"))
        {
            if (!lexer.TryKeyword("FROM"))
            {
                return;
            }

            var table = FindTable(lexer.ReadIdentifier());
            if (table is null || !lexer.TryKeyword("WHERE"))
            {
                return;
            }

            var conditions = new List<(int Index, HsqlValue Value)>();
            do
            {
                var column = lexer.ReadIdentifier();
                if (!lexer.TryConsume('='))
                {
                    // "X IS NULL" form.
                    if (lexer.TryKeyword("IS") && lexer.TryKeyword("NULL"))
                    {
                        conditions.Add((table.IndexOf(column), HsqlValue.Null));
                        continue;
                    }

                    throw new FormatException("Unsupported DELETE condition.");
                }

                conditions.Add((table.IndexOf(column), lexer.ReadValue()));
            }
            while (lexer.TryKeyword("AND"));

            var match = table.Rows.FindIndex(r => conditions.All(c => c.Index >= 0 && c.Index < r.Length && ValueEquals(r[c.Index], c.Value)));
            if (match >= 0)
            {
                table.Rows.RemoveAt(match);
            }
        }
        else if (lexer.TryKeyword("CREATE"))
        {
            lexer.TryKeyword("MEMORY");
            lexer.TryKeyword("CACHED");
            lexer.TryKeyword("TEXT");
            if (!lexer.TryKeyword("TABLE"))
            {
                return;
            }

            var name = Qualify(lexer.ReadIdentifier());
            lexer.Expect('(');
            var body = ReadBalanced(sql, lexer.Position);
            var columns = ParseColumns(body);
            _tables[name] = new HsqlTable(name, columns);
            if (sql.Contains(" CACHED TABLE ", StringComparison.OrdinalIgnoreCase))
            {
                Warnings.Add($"Table {name} is a CACHED table; its rows live in the binary .data file and cannot be read.");
            }
        }
        else if (lexer.TryKeyword("SET"))
        {
            if (lexer.TryKeyword("SCHEMA"))
            {
                _schema = lexer.ReadIdentifier();
            }
            else if (lexer.TryKeyword("FILES") && lexer.TryKeyword("LOB") && lexer.TryKeyword("SCALE"))
            {
                if (lexer.ReadValue().AsLong() is long kb and > 0 and <= 1024)
                {
                    _lobBlockSize = (int)kb * 1024;
                }
            }
        }
        else if (lexer.TryKeyword("DROP") && lexer.TryKeyword("TABLE"))
        {
            _tables.Remove(Qualify(lexer.ReadIdentifier()));
        }
    }

    private HsqlTable? FindTable(string name)
    {
        if (_tables.TryGetValue(Qualify(name), out var table))
        {
            return table;
        }

        // SYSTEM_LOBS tables are built in; they never appear in a CREATE statement.
        var qualified = Qualify(name);
        IReadOnlyList<string>? columns = qualified.ToUpperInvariant() switch
        {
            "SYSTEM_LOBS.BLOCKS" => ["BLOCK_ADDR", "BLOCK_COUNT", "TX_ID"],
            "SYSTEM_LOBS.LOBS" => ["BLOCK_ADDR", "BLOCK_COUNT", "BLOCK_OFFSET", "LOB_ID"],
            "SYSTEM_LOBS.LOB_IDS" => ["LOB_ID", "LOB_LENGTH", "LOB_USAGE_COUNT", "LOB_TYPE"],
            _ => null,
        };
        if (columns is null)
        {
            return null;
        }

        return _tables[qualified] = new HsqlTable(qualified, columns);
    }

    private string Qualify(string name) => name.Contains('.', StringComparison.Ordinal) ? name : $"{_schema}.{name}";

    private static bool ValueEquals(HsqlValue a, HsqlValue b)
    {
        if (a.IsNull || b.IsNull)
        {
            return a.IsNull && b.IsNull;
        }

        if (a.AsLong() is long la && b.AsLong() is long lb)
        {
            return la == lb;
        }

        if (a.AsDouble() is double da && b.AsDouble() is double db)
        {
            return da.Equals(db);
        }

        if (a.Value is byte[] ba && b.Value is byte[] bb)
        {
            return ba.AsSpan().SequenceEqual(bb);
        }

        return string.Equals(a.AsString(), b.AsString(), StringComparison.Ordinal);
    }

    private static string ReadBalanced(string sql, int start)
    {
        var depth = 1;
        var inString = false;
        var inQuoted = false;
        for (var i = start; i < sql.Length; i++)
        {
            var c = sql[i];
            if (inString)
            {
                inString = c != '\'';
                continue;
            }

            if (inQuoted)
            {
                inQuoted = c != '"';
                continue;
            }

            switch (c)
            {
                case '\'': inString = true; break;
                case '"': inQuoted = true; break;
                case '(': depth++; break;
                case ')':
                    if (--depth == 0)
                    {
                        return sql[start..i];
                    }

                    break;
            }
        }

        throw new FormatException("Unbalanced parentheses in CREATE TABLE.");
    }

    private static List<string> ParseColumns(string body)
    {
        var columns = new List<string>();
        foreach (var definition in SplitTopLevel(body))
        {
            var d = definition.Trim();
            if (d.Length == 0)
            {
                continue;
            }

            var first = d.Split([' ', '\t', '('], 2)[0].ToUpperInvariant();
            if (first is "CONSTRAINT" or "PRIMARY" or "FOREIGN" or "UNIQUE" or "CHECK")
            {
                continue;
            }

            string name;
            if (d[0] == '"')
            {
                var end = d.IndexOf('"', 1);
                name = end > 0 ? d[1..end] : d.Trim('"');
            }
            else
            {
                name = first;
            }

            columns.Add(name);
        }

        return columns;
    }

    private static IEnumerable<string> SplitTopLevel(string body)
    {
        var depth = 0;
        var start = 0;
        var inString = false;
        var inQuoted = false;
        for (var i = 0; i < body.Length; i++)
        {
            var c = body[i];
            if (inString)
            {
                inString = c != '\'';
                continue;
            }

            if (inQuoted)
            {
                inQuoted = c != '"';
                continue;
            }

            switch (c)
            {
                case '\'': inString = true; break;
                case '"': inQuoted = true; break;
                case '(': depth++; break;
                case ')': depth--; break;
                case ',' when depth == 0:
                    yield return body[start..i];
                    start = i + 1;
                    break;
            }
        }

        yield return body[start..];
    }

    public override string ToString() =>
        string.Join(", ", _tables.Values.Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.Name}({t.Rows.Count})")));
}
