using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace Cantibeam.Mobile.Ui.Services;

/// <summary>
/// The app's translations, done as the portal and the desktop app do them: the English text is the key, and each
/// language is an embedded JSON file of English text to translation. A missing translation shows the English text,
/// which is also how a reason the portal already translated passes through unchanged.
/// </summary>
public sealed class MobileText
{
    /// <summary>The languages of the app: those of the portal.</summary>
    public static IReadOnlyList<string> Languages { get; } = ["en", "nl", "de", "fr", "es"];

    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> Catalogues = new(StringComparer.Ordinal);

    /// <summary>The language in use.</summary>
    public string Language { get; private set; } = "en";

    /// <summary>The culture for dates and numbers.</summary>
    public CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en");

    /// <summary>Raised when the language changed, so the layout shows its texts again.</summary>
    public event Action? Changed;

    /// <summary>Switches to <paramref name="language"/> when the app has it, else to English.</summary>
    public void Use(string? language)
    {
        var code = language is { Length: >= 2 } && Languages.Contains(language[..2].ToLowerInvariant()) ? language[..2].ToLowerInvariant() : "en";
        if (code == Language)
        {
            return;
        }

        Language = code;
        Culture = CultureInfo.GetCultureInfo(code);
        Changed?.Invoke();
    }

    /// <summary>The translation of an English text.</summary>
    public string T(string english)
    {
        ArgumentNullException.ThrowIfNull(english);
        return Catalogue(Language).TryGetValue(english, out var text) && text.Length > 0 ? text : english;
    }

    /// <summary>Translates an English format string and fills in the arguments.</summary>
    public string F(string english, params object?[] args) => string.Format(Culture, T(english), args);

    /// <summary>The texts of a language; empty for English and for a language without a file.</summary>
    internal static IReadOnlyDictionary<string, string> Catalogue(string language) => Catalogues.GetOrAdd(language, static code =>
    {
        using var stream = typeof(MobileText).Assembly.GetManifestResourceStream($"Cantibeam.Mobile.Ui.Languages.{code}.json");
        if (stream is null)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        // Read as a document: the phones' builds trim away what reflection-based reading needs.
        using var document = JsonDocument.Parse(stream);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in document.RootElement.EnumerateObject())
        {
            texts[entry.Name] = entry.Value.GetString() ?? string.Empty;
        }

        return texts;
    });
}
