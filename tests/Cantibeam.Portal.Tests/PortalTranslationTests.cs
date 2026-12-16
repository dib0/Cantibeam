using Cantibeam.Portal.Services;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cantibeam.Portal.Tests;

/// <summary>
/// Every English text the portal shows (pages, view models, service messages, e-mails) must have a translation in
/// each language, in the portal's own file or the desktop app's (which the portal also reads), with the same
/// placeholders; and the portal's files must not keep texts no longer used.
/// </summary>
public sealed partial class PortalTranslationTests
{
    public static TheoryData<string> Languages => ["nl", "de", "fr", "es"];

    [Theory]
    [MemberData(nameof(Languages))]
    public void Every_portal_text_is_translated(string language)
    {
        var portal = Load("Cantibeam.Portal.Services", language);
        var app = Load("Cantibeam.App", language);
        var missing = UsedTexts()
            .Where(text => !(portal.TryGetValue(text, out var t) && !string.IsNullOrWhiteSpace(t)) && !(app.TryGetValue(text, out var a) && !string.IsNullOrWhiteSpace(a)))
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(missing.Count == 0, $"{language}.json lacks {missing.Count}:{Environment.NewLine}{string.Join(Environment.NewLine, missing)}");
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Portal_translation_files_hold_no_unused_texts(string language)
    {
        var used = UsedTexts();
        var unused = Load("Cantibeam.Portal.Services", language).Keys.Where(key => !used.Contains(key)).ToList();
        Assert.True(unused.Count == 0, $"{language}.json has unused texts:{Environment.NewLine}{string.Join(Environment.NewLine, unused)}");
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Portal_translations_keep_placeholders(string language)
    {
        foreach (var (english, translated) in Load("Cantibeam.Portal.Services", language))
        {
            Assert.True(Placeholders(english).SequenceEqual(Placeholders(translated)), $"Placeholders differ: {english} / {translated}");
        }
    }

    private static readonly string[] PortalProjects = ["Cantibeam.Portal", "Cantibeam.Portal.Services"];

    /// <summary>The English texts in the portal's sources: the first text argument of each translating call.</summary>
    internal static HashSet<string> UsedTexts()
    {
        var root = RepoRoot();
        var texts = new HashSet<string>(StringComparer.Ordinal);
        var sources = PortalProjects
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(root, "src", p), "*.*", SearchOption.AllDirectories))
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        foreach (var file in sources)
        {
            var source = File.ReadAllText(file);
            foreach (var pattern in new[] { CallRegex(), LanguageCallRegex(), ExceptionRegex(), RequireTextRegex(), DoneRegex(), AuditActionRegex() })
            {
                foreach (Match m in pattern.Matches(source))
                {
                    texts.Add(Unescape(m.Groups["text"].Value));
                }
            }

            // Choices passed to a translating call or as a "done" message: cond ? "this" : "that".
            if (file.Contains("ViewModels", StringComparison.Ordinal) || file.EndsWith(".razor", StringComparison.Ordinal))
            {
                foreach (Match m in ChoiceRegex().Matches(source))
                {
                    texts.Add(Unescape(m.Groups["a"].Value));
                    texts.Add(Unescape(m.Groups["b"].Value));
                }
            }
        }

        // Not texts for people: no letters, protocol codes such as access_denied, and language codes passed along.
        texts.RemoveWhere(t => !t.Any(char.IsLetter) || t.Contains('_', StringComparison.Ordinal) || PortalText.IsSupported(t));
        return texts;
    }

    private static string Unescape(string text) => WebUtility.HtmlDecode(text.Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\\"", "\"", StringComparison.Ordinal));

    private static List<string> Placeholders(string text) => [.. PlaceholderRegex().Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal)];

    private static Dictionary<string, string> Load(string project, string language)
    {
        var path = Path.Combine(RepoRoot(), "src", project, "Languages", language + ".json");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Cantibeam.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private const string Text = "\"(?<text>(?:[^\"\\\\]|\\\\.)+)\"";

    // T("…"), F("…"), PortalText.T("…"), PortalText.F("…"), also as @T("…") in pages.
    [GeneratedRegex(@"(?<![\w.])(?:PortalText\.)?[TF]\(\s*" + Text)]
    private static partial Regex CallRegex();

    // FIn(language, "…") and T(language, "…").
    [GeneratedRegex(@"(?<![\w.])(?:PortalText\.)?(?:FIn|T)\(\s*[\w.!]+\s*,\s*" + Text)]
    private static partial Regex LanguageCallRegex();

    // PortalException.Invalid("…"), new PortalException(PortalErrorKind.X, "…"), OAuth messages are not shown translated.
    [GeneratedRegex(@"(?:PortalException\.(?:Invalid|Conflict)\(\s*|new PortalException\(\s*PortalErrorKind\.\w+\s*,\s*)" + Text)]
    private static partial Regex ExceptionRegex();

    // RequireText(value, 200, "…").
    [GeneratedRegex(@"RequireText\([^,]+,\s*\d+\s*,\s*" + Text)]
    private static partial Regex RequireTextRegex();

    // RunAsync(…, "done") and ActAsync(…, "done"): the message after the action.
    [GeneratedRegex(@"(?:RunAsync|ActAsync)\((?:[^""]|""(?:[^""\\]|\\.)*"")*?,\s*" + Text + @"\)\.?")]
    private static partial Regex DoneRegex();

    [GeneratedRegex(@"\?\s*""(?<a>(?:[^""\\]|\\.)+ (?:[^""\\]|\\.)*)""\s*:\s*""(?<b>(?:[^""\\]|\\.)+)""")]
    private static partial Regex ChoiceRegex();

    // The descriptions of activity log entries: AuditAction.X => "text", shown translated.
    [GeneratedRegex(@"AuditAction\.\w+\s*=>\s*" + Text)]
    private static partial Regex AuditActionRegex();

    [GeneratedRegex(@"\{\d+(?::[^}]+)?\}")]
    private static partial Regex PlaceholderRegex();
}
