using System.Text;
using Cantibeam.Import.Quelea.Hsqldb;

namespace Cantibeam.Tests;

/// <summary>The HSQLDB .script/.log/.lobs reader behind the Quelea import, on hand-written files.</summary>
public sealed class HsqlDatabaseTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-hsql-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string BasePath => Path.Combine(_dir, "db");

    private async Task<HsqlDatabase> LoadAsync(string? script, string? log = null)
    {
        if (script is not null)
        {
            await File.WriteAllTextAsync(BasePath + ".script", script, Ct);
        }

        if (log is not null)
        {
            await File.WriteAllTextAsync(BasePath + ".log", log, Ct);
        }

        return await HsqlDatabase.LoadAsync(BasePath, Ct);
    }

    private static object?[] Row(HsqlTable table, int index) => [.. table.Rows[index].Select(v => v.Value)];

    [Fact]
    public async Task A_database_needs_a_script_or_a_log()
    {
        var error = await Assert.ThrowsAsync<FileNotFoundException>(() => HsqlDatabase.LoadAsync(BasePath, Ct));
        Assert.Equal(BasePath + ".script", error.FileName);
    }

    [Fact]
    public async Task Create_table_reads_column_names_past_types_defaults_and_constraints()
    {
        var db = await LoadAsync("""
            CREATE MEMORY TABLE PUBLIC.T(ID BIGINT NOT NULL PRIMARY KEY,NAME VARCHAR(10) DEFAULT 'a,(b',"use" BOOLEAN,"odd,name" INT,PRICE DECIMAL(10,2),CONSTRAINT PK PRIMARY KEY(ID),UNIQUE(NAME),FOREIGN KEY(ID) REFERENCES X(ID),CHECK(ID>0),)
            CREATE INDEX IDX ON PUBLIC.T(NAME)
            CREATE TABLE PLAIN(A INT)
            """);

        Assert.Empty(db.Warnings);
        var table = db.Table("T")!;
        Assert.Equal(["ID", "NAME", "use", "odd,name", "PRICE"], table.Columns);
        Assert.Equal(1, table.IndexOf("name"));
        Assert.Equal(-1, table.IndexOf("missing"));
        Assert.Same(table, db.Table("public.t"));
        Assert.NotNull(db.Table("PLAIN"));
        Assert.Null(db.Table("IDX"));
    }

    [Fact]
    public async Task Insert_reads_every_kind_of_literal()
    {
        var db = await LoadAsync("""
            CREATE MEMORY TABLE PUBLIC.T(A INT,B INT,C INT,D INT,E INT,F INT,G INT,H INT,I INT,J INT)
            INSERT INTO T VALUES('it''s \u00e9 \uZZZZ',-42,+7,1.5E1,.5,X'0aff',TRUE,false,NULL,DATE'2020-01-31')
            INSERT INTO T VALUES()
            INSERT INTO "PUBLIC"."T" VALUES ( 1 )
            """);

        Assert.Empty(db.Warnings);
        var table = db.Table("T")!;
        Assert.Equal(["it's é \\uZZZZ", -42L, 7L, 15d, 0.5d, new byte[] { 0x0a, 0xff }, true, false, null, "2020-01-31"], Row(table, 0));
        Assert.Empty(table.Rows[1]);
        Assert.Equal([1L], Row(table, 2));
        Assert.True(table.Get(table.Rows[2], "B").IsNull); // past the end of a short row
        Assert.True(table.Get(table.Rows[2], "nope").IsNull);
    }

    [Fact]
    public async Task Statements_for_unknown_tables_or_other_forms_are_ignored()
    {
        var db = await LoadAsync("""
            CREATE MEMORY TABLE PUBLIC.T(A INT)
            INSERT T VALUES(1)
            INSERT INTO NOPE VALUES(1)
            INSERT INTO T SELECT * FROM X
            DELETE T WHERE A=1
            DELETE FROM NOPE WHERE A=1
            DELETE FROM T
            CREATE USER SA PASSWORD DIGEST 'x'
            SET DATABASE UNIQUE NAME X
            SET FILES LOB SCALE 0
            GRANT DBA TO SA
            """);

        Assert.Empty(db.Warnings);
        Assert.Empty(db.Table("T")!.Rows);
        Assert.Equal("PUBLIC.T(0)", db.ToString());
    }

    [Fact]
    public async Task Damaged_lines_become_warnings_with_their_line_number()
    {
        var db = await LoadAsync("""
            CREATE MEMORY TABLE PUBLIC.T(A INT,B INT)
            INSERT INTO T VALUES(1,2
            INSERT INTO T VALUES(SOMETHING)
            INSERT INTO T VALUES('open
            INSERT INTO T VALUES(1-2-3)
            INSERT INTO T VALUES(
            INSERT INTO "T VALUES(1)
            INSERT INTO T VALUES(,)
            DELETE FROM T WHERE A>1
            CREATE MEMORY TABLE PUBLIC.U(A INT
            INSERT INTO T VALUES(5,6)
            """);

        Assert.Equal(
            [
                "db.script line 2: Expected ')' at position 24.",
                "db.script line 3: Unsupported literal 'SOMETHING'.",
                "db.script line 4: Unterminated string literal.",
                "db.script line 5: Invalid number '1-2-3'.",
                "db.script line 6: Unexpected end of statement.",
                "db.script line 7: Unterminated quoted identifier.",
                "db.script line 8: Expected identifier at position 21.",
                "db.script line 9: Unsupported DELETE condition.",
                "db.script line 10: Unbalanced parentheses in CREATE TABLE.",
            ],
            db.Warnings);
        Assert.Equal([5L, 6L], Row(db.Table("T")!, 0));
        Assert.Null(db.Table("U"));
    }

    [Fact]
    public async Task No_more_than_fifty_warnings_are_kept()
    {
        var db = await LoadAsync(string.Concat(Enumerable.Repeat("INSERT INTO T VALUES('x\n", 60)) + "CREATE MEMORY TABLE PUBLIC.T(A INT)\n");
        Assert.Empty(db.Warnings); // T does not exist yet, so the inserts are skipped quietly

        var bad = await LoadAsync("CREATE MEMORY TABLE PUBLIC.T(A INT)\n" + string.Concat(Enumerable.Repeat("INSERT INTO T VALUES('x\n", 60)));
        Assert.Equal(50, bad.Warnings.Count);
        Assert.Equal("db.script line 51: Unterminated string literal.", bad.Warnings[^1]);
    }

    [Fact]
    public async Task Cached_tables_are_reported_because_their_rows_are_not_in_the_script()
    {
        var db = await LoadAsync("CREATE CACHED TABLE PUBLIC.BIG(A INT)\n");
        Assert.Equal(["Table PUBLIC.BIG is a CACHED table; its rows live in the binary .data file and cannot be read."], db.Warnings);
        Assert.Equal(["A"], db.Table("BIG")!.Columns);
    }

    [Fact]
    public async Task Delete_matches_numbers_text_binary_booleans_and_nulls()
    {
        var db = await LoadAsync("""
            CREATE MEMORY TABLE PUBLIC.T(ID INT,NUM DOUBLE,TXT VARCHAR(10),BIN VARBINARY(4),FLAG BOOLEAN)
            INSERT INTO T VALUES(1,1.5E0,'one',X'01',TRUE)
            INSERT INTO T VALUES(2,2.5E0,'two',X'02',FALSE)
            INSERT INTO T VALUES(3,3.5E0,NULL,X'03',TRUE)
            INSERT INTO T VALUES(4,4.5E0,'four',NULL,TRUE)
            INSERT INTO T VALUES(5,5.5E0,'five',X'05',TRUE)
            INSERT INTO T VALUES(6,6.5E0,'six',X'06',TRUE)
            DELETE FROM T WHERE NUM=1.5E0 AND TXT='one'
            DELETE FROM T WHERE BIN=X'02' AND FLAG=FALSE
            DELETE FROM T WHERE TXT IS NULL
            DELETE FROM T WHERE ID=4 AND BIN=X'04'
            DELETE FROM T WHERE MISSING=5
            DELETE FROM T WHERE ID=5 AND TXT=NULL
            DELETE FROM T WHERE NUM=6.25E0
            """);

        Assert.Empty(db.Warnings);
        Assert.Equal([4L, 5L, 6L], db.Table("T")!.Rows.Select(r => r[0].AsLong()));
    }

    [Fact]
    public async Task Drop_table_and_set_schema_change_which_tables_exist()
    {
        var db = await LoadAsync("""
            CREATE SCHEMA OTHER AUTHORIZATION DBA
            SET SCHEMA OTHER
            CREATE MEMORY TABLE T(A INT)
            INSERT INTO T VALUES(1)
            SET SCHEMA PUBLIC
            CREATE MEMORY TABLE T(B INT)
            CREATE MEMORY TABLE GONE(C INT)
            DROP TABLE GONE
            """);

        Assert.Equal(["A"], db.Table("OTHER.T")!.Columns);
        Assert.Single(db.Table("OTHER.T")!.Rows);
        Assert.Equal(["B"], db.Table("T")!.Columns);
        Assert.Null(db.Table("GONE"));
        Assert.Equal(["OTHER.T", "PUBLIC.T"], db.Tables.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_log_applies_rows_only_when_their_session_commits()
    {
        var db = await LoadAsync(
            "CREATE MEMORY TABLE PUBLIC.T(A INT)\nINSERT INTO T VALUES(1)\n",
            """
            /*C2*/INSERT INTO T VALUES(2)
            /*C3*/INSERT INTO T VALUES(3)
            /*C3*/DELETE FROM T WHERE A=1
            /*C2*/COMMIT
            /*C3*/ROLLBACK
            /*C4*/SET SCHEMA OTHER
            /*C4*/CREATE MEMORY TABLE T(Z INT)
            /*C4*/INSERT INTO T VALUES(40)
            /*C2*/INSERT INTO T VALUES(4)
            /*C4*/COMMIT
            /*C2*/commit
            /*C9*/COMMIT
            /*C5 no end marker
            INSERT INTO T VALUES(99)

            """);

        Assert.Empty(db.Warnings);
        Assert.Equal([1L, 2L, 4L], db.Table("T")!.Rows.Select(r => r[0].AsLong()));
        Assert.Equal([40L], db.Table("OTHER.T")!.Rows.Select(r => r[0].AsLong()));
    }

    [Fact]
    public async Task A_log_without_a_script_rebuilds_the_database()
    {
        var db = await LoadAsync(null, "CREATE MEMORY TABLE PUBLIC.T(A INT)\nINSERT INTO T VALUES(7)\nCOMMIT\n");
        Assert.Equal([7L], db.Table("T")!.Rows.Select(r => r[0].AsLong()));
    }

    [Fact]
    public async Task Lobs_are_put_together_from_their_blocks()
    {
        // With a lob scale of 1 a block is 1 KB. Lob 7 is 1500 bytes: block 2 first, then block 0.
        var lobs = new byte[3 * 1024];
        lobs.AsSpan(2048, 1024).Fill((byte)'A');
        lobs.AsSpan(0, 1024).Fill((byte)'B');
        await File.WriteAllBytesAsync(BasePath + ".lobs", lobs, Ct);
        var db = await LoadAsync("""
            SET FILES LOB SCALE 1
            SET SCHEMA SYSTEM_LOBS
            INSERT INTO BLOCKS VALUES(3,100,0)
            INSERT INTO LOBS VALUES(0,1,1,7)
            INSERT INTO LOBS VALUES(2,1,0,7)
            INSERT INTO LOBS VALUES(1,1,9,7)
            INSERT INTO LOB_IDS VALUES(7,1500,1,30)
            INSERT INTO LOB_IDS VALUES(8,99999999999,1,30)
            INSERT INTO LOB_IDS VALUES(9,NULL,1,30)
            """);

        var bytes = await db.ReadLobAsync(7, Ct);

        Assert.NotNull(bytes);
        Assert.Equal(1500, bytes.Length);
        Assert.All(bytes.AsSpan(0, 1024).ToArray(), b => Assert.Equal((byte)'A', b));
        Assert.All(bytes.AsSpan(1024).ToArray(), b => Assert.Equal((byte)'B', b));
        Assert.Null(await db.ReadLobAsync(8, Ct)); // implausibly large
        Assert.Null(await db.ReadLobAsync(9, Ct)); // no length
        Assert.Null(await db.ReadLobAsync(10, Ct)); // unknown id
    }

    [Fact]
    public async Task Lobs_need_the_lobs_file_and_tables()
    {
        var withoutTables = await LoadAsync("CREATE MEMORY TABLE PUBLIC.T(A INT)\n");
        Assert.Null(await withoutTables.ReadLobAsync(1, Ct));

        var withoutFile = await LoadAsync("SET SCHEMA SYSTEM_LOBS\nINSERT INTO LOBS VALUES(0,1,0,1)\nINSERT INTO LOB_IDS VALUES(1,10,1,30)\n");
        Assert.Null(await withoutFile.ReadLobAsync(1, Ct));
    }

    [Fact]
    public void Values_convert_between_kinds()
    {
        Assert.Equal("NULL", HsqlValue.Null.ToString());
        Assert.Null(HsqlValue.Null.AsString());
        Assert.Equal("true", new HsqlValue(true).AsString());
        Assert.Equal("false", new HsqlValue(false).ToString());
        Assert.Equal("1.5", new HsqlValue(1.5d).AsString());
        Assert.Equal("System.Byte[]", new HsqlValue(new byte[] { 1 }).AsString());

        Assert.Equal(12, new HsqlValue(12.9m).AsLong());
        Assert.Equal(12, new HsqlValue(12.9d).AsLong());
        Assert.Equal(-3, new HsqlValue("-3").AsLong());
        Assert.Null(new HsqlValue("three").AsLong());
        Assert.Null(new HsqlValue(true).AsLong());

        Assert.Equal(2d, new HsqlValue(2L).AsDouble());
        Assert.Equal(2.5d, new HsqlValue(2.5m).AsDouble());
        Assert.Null(new HsqlValue("2").AsDouble());

        Assert.True(new HsqlValue(1L).AsBool());
        Assert.False(new HsqlValue(0L).AsBool());
        Assert.Null(new HsqlValue("true").AsBool());

        Assert.Equal(new byte[] { 1, 2 }, new HsqlValue(new byte[] { 1, 2 }).AsBytes());
        Assert.Null(new HsqlValue("x").AsBytes());
    }

    [Fact]
    public void The_lexer_reads_qualified_identifiers_and_reports_position()
    {
        var lexer = new HsqlLexer("  a.\"Mixed\".c_1 ;");
        Assert.Equal("A.Mixed.C_1", lexer.ReadIdentifier());
        Assert.False(lexer.AtEnd);
        Assert.False(lexer.TryKeyword("SELECT"));
        Assert.True(lexer.TryConsume(';'));
        Assert.True(lexer.AtEnd);
        Assert.Equal(17, lexer.Position);

        var keywords = new HsqlLexer("INSERTED INSERT");
        Assert.False(keywords.TryKeyword("INSERT")); // whole words only
        Assert.Equal(0, keywords.Position);
    }

    [Fact]
    public async Task Utf8_scripts_with_a_byte_order_mark_still_read()
    {
        await File.WriteAllTextAsync(BasePath + ".script", "CREATE MEMORY TABLE PUBLIC.T(A INT)\nINSERT INTO T VALUES('é')\n", new UTF8Encoding(true), Ct);
        var db = await HsqlDatabase.LoadAsync(BasePath, Ct);
        Assert.Equal("é", db.Table("T")!.Rows[0][0].AsString());
    }
}
