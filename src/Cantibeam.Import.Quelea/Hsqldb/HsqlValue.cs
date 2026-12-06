namespace Cantibeam.Import.Quelea.Hsqldb;

/// <summary>A literal from an HSQLDB script: null, string, number, boolean or binary.</summary>
internal readonly record struct HsqlValue(object? Value)
{
    public static readonly HsqlValue Null = new(null);

    public bool IsNull => Value is null;

    public string? AsString() => Value switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => Value.ToString(),
    };

    public long? AsLong() => Value switch
    {
        long l => l,
        decimal d => (long)d,
        double d => (long)d,
        string s when long.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var l) => l,
        _ => null,
    };

    public double? AsDouble() => Value switch
    {
        long l => l,
        decimal d => (double)d,
        double d => d,
        _ => null,
    };

    public bool? AsBool() => Value switch
    {
        bool b => b,
        long l => l != 0,
        _ => null,
    };

    public byte[]? AsBytes() => Value as byte[];

    public override string ToString() => AsString() ?? "NULL";
}
