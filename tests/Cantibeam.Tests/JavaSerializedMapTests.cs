using System.Text;
using Cantibeam.Import.Quelea.Java;

namespace Cantibeam.Tests;

/// <summary>Writes Java serialization streams the way ObjectOutputStream writes a HashMap.</summary>
internal sealed class JavaStream : IDisposable
{
    public void Dispose() => _bytes.Dispose();

    private readonly MemoryStream _bytes = new();

    public JavaStream U8(params byte[] values)
    {
        _bytes.Write(values);
        return this;
    }

    public JavaStream U16(int value) => U8((byte)(value >> 8), (byte)value);

    public JavaStream I32(int value) => U8((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);

    public JavaStream I64(long value) => I32((int)(value >> 32)).I32((int)value);

    /// <summary>A length-prefixed string; for text without NUL or characters outside the BMP, UTF-8 equals Java's modified UTF-8.</summary>
    public JavaStream Utf(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return U16(bytes.Length).U8(bytes);
    }

    public JavaStream String(string text) => U8(0x74).Utf(text);

    /// <summary>The stream header, the map's class descriptor and its loadFactor/threshold fields.</summary>
    public static JavaStream MapHeader(string className = "java.util.HashMap") =>
        new JavaStream()
            .U16(0xACED).U16(5)
            .U8(0x73, 0x72).Utf(className).I64(0x0507DAC1C31660D1).U8(0x03)
            .U16(2).U8((byte)'F').Utf("loadFactor").U8((byte)'I').Utf("threshold")
            .U8(0x78, 0x70)
            .I32(0x3F400000).I32(12);

    public JavaStream Block(int size) => U8(0x77, 8).I32(16).I32(size);

    public static byte[] Map(params (string Key, string Value)[] entries)
    {
        var stream = MapHeader().Block(entries.Length);
        foreach (var (key, value) in entries)
        {
            stream.String(key).String(value);
        }

        return stream.ToArray();
    }

    public byte[] ToArray() => _bytes.ToArray();
}

public sealed class JavaSerializedMapTests
{
    [Fact]
    public void Reads_a_hash_map_of_strings()
    {
        var map = JavaSerializedMap.TryRead(JavaStream.Map(("Nederlands", "Couplet 1\nO grote God"), ("Deutsch", "Großer Gott €")));
        Assert.Equal(new Dictionary<string, string> { ["Nederlands"] = "Couplet 1\nO grote God", ["Deutsch"] = "Großer Gott €" }, map);
    }

    [Theory]
    [InlineData("java.util.LinkedHashMap")]
    [InlineData("java.util.Hashtable")]
    public void Reads_other_map_classes(string className)
    {
        var bytes = JavaStream.MapHeader(className).Block(1).String("a").String("b").ToArray();
        Assert.Equal(new Dictionary<string, string> { ["a"] = "b" }, JavaSerializedMap.TryRead(bytes));
    }

    [Fact]
    public void Reads_back_references_long_strings_and_skips_null_values()
    {
        // Handles: 0 = class name, 1 = the map, 2 = "same", 3 = "long".
        var longText = new JavaStream().U8((byte)'n', 0xC0, 0x80, 0xED, 0xA0, 0xBD, 0xED, 0xB8, 0x80).ToArray(); // "n", NUL, U+1F600 as a surrogate pair
        var bytes = JavaStream.MapHeader().Block(4)
            .String("same").U8(0x71).I32(0x7E0002)
            .U8(0x7C).I64(longText.Length).U8(longText)
            .U8(0x71).I32(0x7E0003)
            .String("empty").U8(0x70)
            .U8(0x70).String("ignored")
            .ToArray();

        var map = JavaSerializedMap.TryRead(bytes);

        Assert.Equal(new Dictionary<string, string> { ["same"] = "same", ["n\0\U0001F600"] = "n\0\U0001F600" }, map);
    }

    [Fact]
    public void Primitive_fields_of_every_size_are_skipped()
    {
        var bytes = new JavaStream()
            .U16(0xACED).U16(5)
            .U8(0x73, 0x72).Utf("java.util.HashMap").I64(1).U8(0x03)
            .U16(8)
            .U8((byte)'B').Utf("b").U8((byte)'Z').Utf("z").U8((byte)'C').Utf("c").U8((byte)'S').Utf("s")
            .U8((byte)'I').Utf("i").U8((byte)'F').Utf("f").U8((byte)'J').Utf("j").U8((byte)'D').Utf("d")
            .U8(0x78, 0x70)
            .U8(1).U8(1).U16(1).U16(1).I32(1).I32(1).I64(1).I64(1)
            .Block(1).String("k").String("v")
            .ToArray();

        Assert.Equal(new Dictionary<string, string> { ["k"] = "v" }, JavaSerializedMap.TryRead(bytes));
    }

    public static TheoryData<string, byte[]> Damaged => new()
    {
        { "empty", [] },
        { "wrong magic", new JavaStream().U16(0xCAFE).U16(5).ToArray() },
        { "wrong version", new JavaStream().U16(0xACED).U16(4).ToArray() },
        { "not an object", new JavaStream().U16(0xACED).U16(5).U8(0x74).ToArray() },
        { "not a class descriptor", new JavaStream().U16(0xACED).U16(5).U8(0x73, 0x70).ToArray() },
        { "another class", JavaStream.MapHeader("java.util.ArrayList").Block(0).ToArray() },
        { "class annotation", new JavaStream().U16(0xACED).U16(5).U8(0x73, 0x72).Utf("java.util.HashMap").I64(1).U8(3).U16(0).U8(0x74).ToArray() },
        { "superclass", new JavaStream().U16(0xACED).U16(5).U8(0x73, 0x72).Utf("java.util.HashMap").I64(1).U8(3).U16(0).U8(0x78, 0x72).ToArray() },
        { "object field", new JavaStream().U16(0xACED).U16(5).U8(0x73, 0x72).Utf("java.util.HashMap").I64(1).U8(3).U16(1).U8((byte)'L').Utf("o").String("Ljava/lang/Object;").U8(0x78, 0x70).ToArray() },
        { "fields cut off", new JavaStream().U16(0xACED).U16(5).U8(0x73, 0x72).Utf("java.util.HashMap").I64(1).U8(3).U16(1).U8((byte)'J').Utf("j").U8(0x78, 0x70).U8(1).ToArray() },
        { "no block data", JavaStream.MapHeader().U8(0x78).ToArray() },
        { "negative size", JavaStream.MapHeader().Block(-1).ToArray() },
        { "huge size", JavaStream.MapHeader().Block(10_001).ToArray() },
        { "missing entries", JavaStream.MapHeader().Block(1).String("a").ToArray() },
        { "bad reference", JavaStream.MapHeader().Block(1).String("a").U8(0x71).I32(0x7E0001).ToArray() },
        { "reference out of range", JavaStream.MapHeader().Block(1).String("a").U8(0x71).I32(0x7E0099).ToArray() },
        { "not a string", JavaStream.MapHeader().Block(1).String("a").U8(0x73).ToArray() },
        { "long string too long", JavaStream.MapHeader().Block(1).String("a").U8(0x7C).I64(17L * 1024 * 1024).ToArray() },
        { "long string negative", JavaStream.MapHeader().Block(1).String("a").U8(0x7C).I64(-1).ToArray() },
        { "four byte utf-8", JavaStream.MapHeader().Block(1).String("a").U8(0x74).U16(4).U8(0xF0, 0x9F, 0x98, 0x80).ToArray() },
    };

    [Theory]
    [MemberData(nameof(Damaged))]
    public void Damaged_streams_give_null_instead_of_throwing(string why, byte[] bytes) =>
        Assert.True(JavaSerializedMap.TryRead(bytes) is null, why);
}
