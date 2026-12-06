using System.Buffers.Binary;
using System.Text;

namespace Cantibeam.Import.Quelea.Java;

/// <summary>
/// Reads a Java-serialized java.util.HashMap&lt;String,String&gt;, the form Hibernate used to store
/// Quelea song translations. This is a strict parser of the stream grammar, not a deserializer:
/// it never instantiates types, so hostile input can only fail to parse.
/// </summary>
internal static class JavaSerializedMap
{
    private const ushort StreamMagic = 0xACED;
    private const byte TcNull = 0x70;
    private const byte TcReference = 0x71;
    private const byte TcClassDesc = 0x72;
    private const byte TcObject = 0x73;
    private const byte TcString = 0x74;
    private const byte TcBlockData = 0x77;
    private const byte TcEndBlockData = 0x78;
    private const byte TcLongString = 0x7C;
    private const int BaseHandle = 0x7E0000;
    private const int MaxEntries = 10_000;

    public static Dictionary<string, string>? TryRead(ReadOnlySpan<byte> data)
    {
        try
        {
            return Read(data);
        }
        catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException or ArgumentOutOfRangeException or DecoderFallbackException)
        {
            return null;
        }
    }

    private static Dictionary<string, string> Read(ReadOnlySpan<byte> data)
    {
        var r = new Reader(data);
        if (r.U16() != StreamMagic || r.U16() != 5)
        {
            throw new FormatException("Not a Java serialization stream.");
        }

        var handles = new List<object?>();
        if (r.U8() != TcObject)
        {
            throw new FormatException("Expected an object.");
        }

        var className = ReadClassDesc(ref r, handles, out var fields);
        if (className is not ("java.util.HashMap" or "java.util.LinkedHashMap" or "java.util.Hashtable"))
        {
            throw new FormatException($"Unexpected class {className}.");
        }

        handles.Add(null); // the map object itself

        // Default field values: loadFactor (float) and threshold (int), plus any primitives.
        foreach (var type in fields)
        {
            r.Skip(type switch
            {
                'B' or 'Z' => 1,
                'C' or 'S' => 2,
                'I' or 'F' => 4,
                'J' or 'D' => 8,
                _ => throw new FormatException("Unexpected object field in map."),
            });
        }

        // writeObject data: block with capacity and size, then key/value objects.
        if (r.U8() != TcBlockData)
        {
            throw new FormatException("Expected block data.");
        }

        var blockLength = r.U8();
        var block = r.Bytes(blockLength);
        var size = BinaryPrimitives.ReadInt32BigEndian(block[^4..]);
        if (size is < 0 or > MaxEntries)
        {
            throw new FormatException("Implausible map size.");
        }

        var map = new Dictionary<string, string>(size, StringComparer.Ordinal);
        for (var i = 0; i < size; i++)
        {
            var key = ReadString(ref r, handles);
            var value = ReadString(ref r, handles);
            if (key is not null && value is not null)
            {
                map[key] = value;
            }
        }

        return map;
    }

    private static string ReadClassDesc(ref Reader r, List<object?> handles, out List<char> primitiveFields)
    {
        if (r.U8() != TcClassDesc)
        {
            throw new FormatException("Expected a class descriptor.");
        }

        var name = r.Utf();
        r.Skip(8); // serialVersionUID
        handles.Add(name);
        r.U8(); // flags
        var count = r.U16();
        primitiveFields = [];
        for (var i = 0; i < count; i++)
        {
            var type = (char)r.U8();
            r.Utf(); // field name
            if (type is 'L' or '[')
            {
                ReadString(ref r, handles); // field type signature
                primitiveFields.Add('L');
            }
            else
            {
                primitiveFields.Add(type);
            }
        }

        // Class annotations end, then the superclass (null for HashMap).
        while (r.Peek() != TcEndBlockData)
        {
            throw new FormatException("Unexpected class annotation.");
        }

        r.U8();
        if (r.U8() != TcNull)
        {
            throw new FormatException("Unexpected superclass.");
        }

        return name;
    }

    private static string? ReadString(ref Reader r, List<object?> handles)
    {
        switch (r.U8())
        {
            case TcNull:
                return null;
            case TcString:
            {
                var s = r.Utf();
                handles.Add(s);
                return s;
            }

            case TcLongString:
            {
                var length = r.I64();
                if (length is < 0 or > 16 * 1024 * 1024)
                {
                    throw new FormatException("String too long.");
                }

                var s = ModifiedUtf8(r.Bytes((int)length));
                handles.Add(s);
                return s;
            }

            case TcReference:
            {
                var handle = r.I32() - BaseHandle;
                return handle >= 0 && handle < handles.Count && handles[handle] is string s ? s : throw new FormatException("Bad reference.");
            }

            default:
                throw new FormatException("Expected a string.");
        }
    }

    /// <summary>Java "modified UTF-8": NUL is 0xC0 0x80 and supplementary characters are surrogate pairs.</summary>
    private static string ModifiedUtf8(ReadOnlySpan<byte> bytes)
    {
        var sb = new StringBuilder(bytes.Length);
        for (var i = 0; i < bytes.Length;)
        {
            int b = bytes[i];
            if (b < 0x80)
            {
                sb.Append((char)b);
                i++;
            }
            else if ((b & 0xE0) == 0xC0)
            {
                sb.Append((char)(((b & 0x1F) << 6) | (bytes[i + 1] & 0x3F)));
                i += 2;
            }
            else if ((b & 0xF0) == 0xE0)
            {
                sb.Append((char)(((b & 0x0F) << 12) | ((bytes[i + 1] & 0x3F) << 6) | (bytes[i + 2] & 0x3F)));
                i += 3;
            }
            else
            {
                throw new FormatException("Invalid modified UTF-8.");
            }
        }

        return sb.ToString();
    }

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _pos;

        public readonly byte Peek() => _data[_pos];

        public byte U8() => _data[_pos++];

        public ushort U16()
        {
            var v = BinaryPrimitives.ReadUInt16BigEndian(_data[_pos..]);
            _pos += 2;
            return v;
        }

        public int I32()
        {
            var v = BinaryPrimitives.ReadInt32BigEndian(_data[_pos..]);
            _pos += 4;
            return v;
        }

        public long I64()
        {
            var v = BinaryPrimitives.ReadInt64BigEndian(_data[_pos..]);
            _pos += 8;
            return v;
        }

        public void Skip(int n)
        {
            if (_pos + n > _data.Length)
            {
                throw new FormatException("Unexpected end of data.");
            }

            _pos += n;
        }

        public ReadOnlySpan<byte> Bytes(int n)
        {
            var slice = _data.Slice(_pos, n);
            _pos += n;
            return slice;
        }

        public string Utf() => ModifiedUtf8(Bytes(U16()));
    }
}
