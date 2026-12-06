namespace Cantibeam.Core;

/// <summary>
/// Translates the few interface texts the core produces (English in, translation out). The program sets
/// <see cref="Translate"/> at startup; by default texts stay English.
/// </summary>
public static class CoreText
{
    public static Func<string, string> Translate { get; set; } = static text => text;

    internal static string T(string english) => Translate(english);

    internal static string F(string english, params object?[] args) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, Translate(english), args);
}
