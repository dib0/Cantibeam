using System.Buffers.Binary;
using System.Text;
using Cantibeam.Import.Songs.Formats;

namespace Cantibeam.Tests;

/// <summary>EasyWorship 2007 and 2009: a Paradox song table with its memo file, written here the way EasyWorship lays them out.</summary>
public sealed class EasyWorshipParadoxTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-ew2009-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Song ID (Int16), Title, Author, Copyright, Administrator, Words (memo), Song Number.
    private static readonly (string Name, byte Type, byte Size)[] Fields =
        [("Song ID", 3, 2), ("Title", 1, 40), ("Author", 1, 40), ("Copyright", 1, 40), ("Administrator", 1, 30), ("Words", 0x0c, 20), ("Song Number", 1, 10)];

    private const int RecordSize = 2 + 40 + 40 + 40 + 30 + 20 + 10;

    private sealed record Row(string Title, string Author, string Copyright, string Admin, string Number, uint MemoPointer, uint MemoLength);

    /// <summary>A Songs.DB with two blocks (the second holds the last record) and code page 852 (Central European).</summary>
    private static byte[] Table(IReadOnlyList<Row> rows, short codePage = 852, short headerSize = 0x800)
    {
        var encoding = EasyWorshipParadox.CodePage(codePage);
        var db = new byte[0x800 + (2 * 1024)];
        BinaryPrimitives.WriteInt16LittleEndian(db.AsSpan(0), RecordSize);
        BinaryPrimitives.WriteInt16LittleEndian(db.AsSpan(2), headerSize);
        db[5] = 1; // 1 KB blocks
        BinaryPrimitives.WriteInt16LittleEndian(db.AsSpan(14), 1);
        BinaryPrimitives.WriteInt16LittleEndian(db.AsSpan(33), (short)Fields.Length);
        BinaryPrimitives.WriteInt16LittleEndian(db.AsSpan(106), codePage);
        for (var i = 0; i < Fields.Length; i++)
        {
            db[120 + (i * 2)] = Fields[i].Type;
            db[121 + (i * 2)] = Fields[i].Size;
        }

        var names = Encoding.ASCII.GetBytes(string.Join('\0', Fields.Select(f => f.Name)) + "\0");
        names.CopyTo(db, 120 + (Fields.Length * 2) + 4 + (Fields.Length * 4) + 261);

        void Block(int number, short next, IReadOnlyList<Row> blockRows)
        {
            var position = 0x800 + ((number - 1) * 1024);
            BinaryPrimitives.WriteInt16LittleEndian(db.AsSpan(position), next);
            BinaryPrimitives.WriteInt16LittleEndian(db.AsSpan(position + 4), (short)((blockRows.Count - 1) * RecordSize));
            for (var r = 0; r < blockRows.Count; r++)
            {
                var record = db.AsSpan(position + 6 + (r * RecordSize), RecordSize);
                var row = blockRows[r];
                BinaryPrimitives.WriteUInt16BigEndian(record, (ushort)(0x8000 | r));
                var offset = 2;
                string[] texts = [row.Title, row.Author, row.Copyright, row.Admin];
                for (var t = 0; t < texts.Length; t++)
                {
                    encoding.GetBytes(texts[t]).CopyTo(record[offset..]);
                    offset += Fields[t + 1].Size;
                }

                if (row.MemoLength > 0)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(record[(offset + 10)..], row.MemoPointer);
                    BinaryPrimitives.WriteUInt32LittleEndian(record[(offset + 14)..], row.MemoLength);
                }

                encoding.GetBytes(row.Number).CopyTo(record[(offset + 20)..]);
            }
        }

        Block(1, 2, rows.Take(rows.Count - 1).ToList());
        Block(2, 0, rows.Skip(rows.Count - 1).ToList());
        return db;
    }

    private const string Grace = @"{\rtf1\ansi\ansicpg1250 Verse 1\par Amazing grace\par\par Chorus\par My chains are gone\par}";
    private const string Holy = @"{\rtf1\ansi Holy, holy, holy\par}";

    /// <summary>A Songs.MB with one single-memo block (type 2) and one block of small memos (type 3).</summary>
    private static byte[] Memos()
    {
        var mb = new byte[0x600];
        mb[0x100] = 2;
        Encoding.ASCII.GetBytes(Grace).CopyTo(mb, 0x109);
        mb[0x300] = 3;
        mb[0x300 + 12 + (5 * 1)] = 0x10; // sub-block 1 starts 16 x 16 bytes into the block
        Encoding.ASCII.GetBytes(Holy).CopyTo(mb, 0x300 + 0x100);
        return mb;
    }

    private async Task<string> FolderAsync(byte[] db, byte[] mb)
    {
        var data = Directory.CreateDirectory(Path.Combine(_dir, "Softouch", "Easyworship", "Default", "Databases", "Data")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(data, "Songs.DB"), db, Ct);
        await File.WriteAllBytesAsync(Path.Combine(data, "Songs.MB"), mb, Ct);
        return Path.Combine(_dir, "Softouch");
    }

    [Fact]
    public async Task Songs_of_EasyWorship_2009_are_read_from_the_paradox_table()
    {
        var folder = await FolderAsync(Table(
        [
            new("Amazing Grace", "John Newton", "Public Domain", "Hope Publishing", "22025", 0x100, (uint)Grace.Length),
            new("Święty", "Anon", "", "", "", 0x300 | 1, (uint)Holy.Length),
            new("No words", "", "", "", "", 0, 0),
        ]), Memos());

        var result = await new EasyWorshipFormat().ReadAsync([folder], cancellationToken: Ct);
        Assert.Equal(["No words"], result.Warnings.Select(w => w.Split('“', '”')[1]));
        Assert.Equal(2, result.Songs.Count);
        var grace = result.Songs[0].Song;
        Assert.Equal(("Amazing Grace", "John Newton", "Public Domain, Administered by Hope Publishing", "22025"), (grace.Title, grace.Author, grace.Copyright, grace.Ccli));
        Assert.Equal("Verse 1\nAmazing grace\n\nChorus\nMy chains are gone", grace.Lyrics);
        Assert.Equal(("Święty", "Holy, holy, holy"), (result.Songs[1].Song.Title, result.Songs[1].Song.Lyrics));
        Assert.EndsWith("Songs.DB#1", result.Songs[1].SourceId, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tables_that_are_not_song_tables_are_reported()
    {
        // A different header size: not a Paradox table, and there is no SongWords.db either.
        var folder = await FolderAsync(Table([new("A", "", "", "", "", 0, 0)], headerSize: 0x1000), Memos());
        var result = await new EasyWorshipFormat().ReadAsync([folder], cancellationToken: Ct);
        Assert.Empty(result.Songs);
        Assert.StartsWith("No EasyWorship song database", result.Warnings.Single(), StringComparison.Ordinal);

        // A Paradox table without Title and Words.
        var table = Table([new("A", "", "", "", "", 0, 0)]);
        var other = Path.Combine(_dir, "Other");
        Directory.CreateDirectory(other);
        var names = 120 + (Fields.Length * 2) + 4 + (Fields.Length * 4) + 261;
        Encoding.ASCII.GetBytes("Xitle").CopyTo(table, names + "Song ID\0".Length);
        await File.WriteAllBytesAsync(Path.Combine(other, "Songs.DB"), table, Ct);
        await File.WriteAllBytesAsync(Path.Combine(other, "Songs.MB"), Memos(), Ct);
        result = await new EasyWorshipFormat().ReadAsync([other], cancellationToken: Ct);
        Assert.Equal("The EasyWorship database could not be read: This EasyWorship table has no songs in it: Title or Words is missing.", result.Warnings.Single());

        // A memo pointing past the end of the memo file gives no words.
        Assert.Equal(1252, EasyWorshipParadox.CodePage(437).CodePage);
        Assert.Equal(1251, EasyWorshipParadox.CodePage(866).CodePage);
        var lost = await FolderAsync(Table([new("Lost", "", "", "", "", 0x5000, 10), new("Bad type", "", "", "", "", 0x200, 10)]), Memos());
        result = await new EasyWorshipFormat().ReadAsync([lost], cancellationToken: Ct);
        Assert.Empty(result.Songs);
        Assert.Equal(2, result.Warnings.Count);
    }
}
