using System.Buffers.Binary;
using System.Text;
using Cantibeam.Core;
using Cantibeam.Core.Songs;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>
/// The song table of EasyWorship 2007 and 2009: a Paradox table (Songs.DB) with its memo file (Songs.MB), read
/// the way OpenLP reads it. Each record has Title, Author, Copyright, Administrator, Song Number and Words; the
/// words are RTF in the memo file, laid out like EasyWorship 6 lyrics.
/// </summary>
internal static class EasyWorshipParadox
{
    private const int HeaderSize = 0x800;
    private const long MaxFileBytes = 512L * 1024 * 1024;

    private const byte StringField = 1;
    private const byte Int16Field = 3;
    private const byte Int32Field = 4;
    private const byte LogicalField = 9;
    private const byte MemoField = 0x0c;
    private const byte BlobField = 0x0d;
    private const byte TimestampField = 0x15;

    private sealed record Field(string Name, byte Type, int Offset, int Size);

    /// <summary>True when the file is a Paradox table rather than an SQLite database.</summary>
    public static bool IsParadox(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> start = stackalloc byte[16];
            return stream.Length >= HeaderSize && stream.ReadAtLeast(start, 16, throwOnEndOfStream: false) == 16
                && !Encoding.ASCII.GetString(start).StartsWith("SQLite format 3", StringComparison.Ordinal)
                && BinaryPrimitives.ReadInt16LittleEndian(start[2..]) == HeaderSize;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static IReadOnlyList<Song> Read(string songsDb, string songsMb, CancellationToken cancellationToken = default)
    {
        var db = ReadAll(songsDb);
        var mb = ReadAll(songsMb);
        if (db.Length < HeaderSize)
        {
            throw Invalid();
        }

        var recordSize = BinaryPrimitives.ReadInt16LittleEndian(db.AsSpan(0));
        var headerSize = BinaryPrimitives.ReadInt16LittleEndian(db.AsSpan(2));
        var blockSize = db[5];
        var firstBlock = BinaryPrimitives.ReadInt16LittleEndian(db.AsSpan(14));
        var fieldCount = BinaryPrimitives.ReadInt16LittleEndian(db.AsSpan(33));
        if (headerSize != HeaderSize || blockSize is < 1 or > 4 || recordSize <= 0 || fieldCount is <= 0 or > 255)
        {
            throw Invalid();
        }

        var encoding = CodePage(BinaryPrimitives.ReadInt16LittleEndian(db.AsSpan(106)));
        var fields = Fields(db, fieldCount, encoding);
        if (fields.Count == 0 || fields[^1].Offset + fields[^1].Size > recordSize)
        {
            throw Invalid();
        }

        var byName = fields.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        if (!byName.TryGetValue("Title", out var title) || !byName.TryGetValue("Words", out var words))
        {
            throw new InvalidDataException(CoreText.T("This EasyWorship table has no songs in it: Title or Words is missing."));
        }

        Field? Optional(string name) => byName.TryGetValue(name, out var field) ? field : null;
        var author = Optional("Author");
        var copyright = Optional("Copyright");
        var administrator = Optional("Administrator");
        var number = Optional("Song Number");

        var songs = new List<Song>();
        var seen = new HashSet<int>();
        int block = firstBlock;
        while (block > 0 && seen.Add(block))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var position = headerSize + ((long)(block - 1) * 1024 * blockSize);
            if (position + 6 > db.Length)
            {
                break;
            }

            var next = BinaryPrimitives.ReadInt16LittleEndian(db.AsSpan((int)position));
            var lastRecord = BinaryPrimitives.ReadInt16LittleEndian(db.AsSpan((int)position + 4));
            var count = Math.Max(0, (lastRecord + recordSize) / recordSize);
            for (var i = 0; i < count; i++)
            {
                var start = position + 6 + ((long)i * recordSize);
                if (start + recordSize > db.Length)
                {
                    break;
                }

                var record = db.AsMemory((int)start, recordSize);
                var rtf = Memo(record.Span, words, mb, encoding);
                var copy = Text(record.Span, copyright, encoding);
                var admin = Text(record.Span, administrator, encoding);
                if (admin.Length > 0)
                {
                    copy = (copy.Length > 0 ? copy + ", " : string.Empty) + CoreText.F("Administered by {0}", admin);
                }

                var song = new Song
                {
                    Title = Text(record.Span, title, encoding),
                    Author = Text(record.Span, author, encoding),
                    Copyright = copy,
                    Ccli = Text(record.Span, number, encoding),
                    Lyrics = rtf.Length == 0 ? string.Empty : EasyWorshipFormat.ConvertLyrics(rtf),
                };
                if (song.Title.Length > 0 || song.Lyrics.Length > 0)
                {
                    songs.Add(song);
                }
            }

            block = next;
        }

        return songs;
    }

    private static List<Field> Fields(byte[] db, int count, Encoding encoding)
    {
        // Types and sizes start at 120; the names follow the table name and other header parts, ended by zeros.
        var namesStart = 120 + (count * 2) + 4 + (count * 4) + 261;
        if (namesStart >= HeaderSize)
        {
            throw Invalid();
        }

        var names = encoding.GetString(db, namesStart, HeaderSize - namesStart).Split('\0');
        if (names.Length < count)
        {
            throw Invalid();
        }

        var fields = new List<Field>(count);
        var offset = 0;
        for (var i = 0; i < count; i++)
        {
            var type = db[120 + (i * 2)];
            var size = type switch
            {
                Int16Field => 2,
                Int32Field => 4,
                LogicalField => 1,
                TimestampField => 8,
                _ => db[121 + (i * 2)],
            };
            fields.Add(new Field(names[i], type, offset, size));
            offset += size;
        }

        return fields;
    }

    private static string Text(ReadOnlySpan<byte> record, Field? field, Encoding encoding)
    {
        if (field is null || field.Type != StringField)
        {
            return string.Empty;
        }

        var value = record.Slice(field.Offset, field.Size);
        var end = value.IndexOf((byte)0);
        return encoding.GetString(end < 0 ? value : value[..end]).Trim();
    }

    /// <summary>The text of a memo field, from the memo file: the record holds where it is and how long.</summary>
    private static string Memo(ReadOnlySpan<byte> record, Field field, byte[] mb, Encoding encoding)
    {
        if (field.Type is not (MemoField or BlobField) || field.Size < 10)
        {
            return string.Empty;
        }

        var value = record.Slice(field.Offset, field.Size);
        if (!value.ContainsAnyExcept((byte)0))
        {
            return string.Empty;
        }

        var pointer = BinaryPrimitives.ReadUInt32LittleEndian(value[^10..]);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(value[^6..]);
        var subBlock = (int)(pointer & 0xff);
        long block = pointer & ~0xffu;
        if (block >= mb.Length)
        {
            return string.Empty;
        }

        long start;
        switch (mb[block])
        {
            case 2:
                start = block + 9;
                break;
            case 3 when subBlock <= 63 && block + 12 + (5 * subBlock) < mb.Length:
                start = block + (mb[block + 12 + (5 * subBlock)] * 16L);
                break;
            default:
                return string.Empty;
        }

        if (start + length > mb.Length)
        {
            return string.Empty;
        }

        var bytes = mb.AsSpan((int)start, (int)length);
        try
        {
            // RTF is ASCII with escapes; a few files hold the code page's own letters instead.
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return encoding.GetString(bytes);
        }
    }

    /// <summary>The Windows code page for the DOS code page in the header; OpenLP saw 852, the others are its guesses.</summary>
    internal static Encoding CodePage(int dosCodePage)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var windows = dosCodePage switch
        {
            852 => 1250,
            737 or 869 => 1253,
            775 => 1257,
            855 or 866 => 1251,
            857 => 1254,
            862 => 1255,
            874 => 874,
            _ => 1252,
        };
        return Encoding.GetEncoding(windows);
    }

    private static byte[] ReadAll(string path)
    {
        if (new FileInfo(path).Length > MaxFileBytes)
        {
            throw new InvalidDataException(CoreText.T("The EasyWorship song table is too large to read."));
        }

        return File.ReadAllBytes(path);
    }

    private static InvalidDataException Invalid() => new(CoreText.T("Songs.DB is not a valid EasyWorship 2007 or 2009 song table."));
}
