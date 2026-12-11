using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Cantibeam.Portal.Services;

/// <summary>
/// The portal's translations, the same way the desktop app does them: the English text is the key, and each
/// language is a JSON file of English text to translation (<c>Languages/&lt;code&gt;.json</c>, embedded). The
/// desktop app's files are embedded too, for texts that come from Cantibeam.Core. A missing translation shows
/// the English text. The language is the current UI culture, set per request from the user's choice.
/// </summary>
public static class PortalText
{
    /// <summary>A language the portal is available in, with its name in that language.</summary>
    public sealed record Language(string Code, string Name);

    /// <summary>The portal's languages: the desktop app's.</summary>
    public static IReadOnlyList<Language> Languages { get; } =
    [
        new("en", "English"),
        new("nl", "Nederlands"),
        new("de", "Deutsch"),
        new("fr", "Français"),
        new("es", "Español"),
    ];

    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> Catalogues = new(StringComparer.Ordinal);

    /// <summary>True for a code in <see cref="Languages"/>.</summary>
    public static bool IsSupported(string? code) => code is not null && Languages.Any(l => l.Code == code);

    /// <summary>The code to use: <paramref name="code"/> when supported, else English.</summary>
    public static string Normalise(string? code) => IsSupported(code) ? code! : "en";

    /// <summary>The language of the current request.</summary>
    public static string Current => Normalise(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

    /// <summary>The translation of an English text in the current language.</summary>
    public static string T(string english) => T(Current, english);

    /// <summary>The translation of an English text in <paramref name="language"/>.</summary>
    public static string T(string language, string english)
    {
        ArgumentNullException.ThrowIfNull(english);
        return Catalogue(Normalise(language)).TryGetValue(english, out var text) && text.Length > 0 ? text : english;
    }

    /// <summary>Translates an English format string and fills in the arguments, in the current language.</summary>
    public static string F(string english, params object?[] args) => FIn(Current, english, args);

    /// <summary>Translates an English format string and fills in the arguments, in <paramref name="language"/>.</summary>
    public static string FIn(string language, string english, params object?[] args) =>
        string.Format(CultureInfo.GetCultureInfo(Normalise(language)), T(language, english), args);

    /// <summary>The message of a refused action, translated.</summary>
    public static string Message(PortalException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Arguments.Count == 0 ? T(error.Message) : F(error.Message, [.. error.Arguments]);
    }

    /// <summary>The portal's own translations of one language (for the tests); empty for English.</summary>
    internal static IReadOnlyDictionary<string, string> PortalCatalogue(string code) => Read($"Cantibeam.Portal.Services.Languages.{code}.json");

    private static IReadOnlyDictionary<string, string> Catalogue(string code) => Catalogues.GetOrAdd(code, static c =>
    {
        if (c == "en")
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        // The desktop app's texts first (Core texts), the portal's own on top.
        var merged = new Dictionary<string, string>(Read($"Cantibeam.Portal.Services.AppLanguages.{c}.json"), StringComparer.Ordinal);
        foreach (var (key, value) in PortalCatalogue(c))
        {
            merged[key] = value;
        }

        return merged;
    });

    private static Dictionary<string, string> Read(string resource)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource);
        return stream is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }
}
