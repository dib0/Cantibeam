using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cantibeam.Tests;

/// <summary>
/// Every English text in the views and every Loc.T / Loc.F / CoreText call must have a translation
/// in each language file, with the same placeholders; and the files must not keep texts no longer used.
/// </summary>
public sealed partial class TranslationTests
{
    private static readonly string[] LibraryProjects = ["Cantibeam.Core", "Cantibeam.Ai", "Cantibeam.Import.Quelea", "Cantibeam.Import.Songs"];

    public static TheoryData<string> Languages => ["nl", "de", "fr", "es"];

    [Theory]
    [MemberData(nameof(Languages))]
    public void Every_interface_text_is_translated(string language)
    {
        var translations = Load(language);
        var missing = UsedTexts().Where(text => !translations.TryGetValue(text, out var t) || string.IsNullOrWhiteSpace(t)).ToList();
        Assert.True(missing.Count == 0, $"{language}.json lacks:{Environment.NewLine}{string.Join(Environment.NewLine, missing)}");
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Translation_files_hold_no_unused_texts(string language)
    {
        var used = UsedTexts();
        var unused = Load(language).Keys.Where(key => !used.Contains(key)).ToList();
        Assert.True(unused.Count == 0, $"{language}.json has unused texts:{Environment.NewLine}{string.Join(Environment.NewLine, unused)}");
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Translations_keep_placeholders_and_access_keys(string language)
    {
        foreach (var (english, translated) in Load(language))
        {
            Assert.Equal(Placeholders(english), Placeholders(translated));
            Assert.True(english.Contains('_', StringComparison.Ordinal) == translated.Contains('_', StringComparison.Ordinal), $"Access key mismatch: {english} / {translated}");
        }
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Translations_are_not_garbled_by_a_wrong_encoding(string language)
    {
        // UTF-8 read as Windows-1252 turns "é" into "Ã©" and "’" into "â€™".
        var garbled = Load(language).Where(t => t.Value.Contains('\u00c3', StringComparison.Ordinal) || t.Value.Contains("\u00e2\u20ac", StringComparison.Ordinal)
            || t.Value.Contains('\u00c2', StringComparison.Ordinal) || t.Value.Contains('\ufffd', StringComparison.Ordinal)).Select(t => t.Key).ToList();
        Assert.True(garbled.Count == 0, $"{language}.json has garbled texts:{Environment.NewLine}{string.Join(Environment.NewLine, garbled)}");
    }

    private static List<string> Placeholders(string text) => [.. PlaceholderRegex().Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal)];

    private static Dictionary<string, string> Load(string language)
    {
        var path = Path.Combine(RepoRoot(), "src", "Cantibeam.App", "Languages", language + ".json");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
    }

    private static HashSet<string> UsedTexts()
    {
        var root = RepoRoot();
        var texts = new HashSet<string>(StringComparer.Ordinal);
        void Add(string text)
        {
            if (text.Any(char.IsLetter))
            {
                texts.Add(text);
            }
        }

        var app = Path.Combine(root, "src", "Cantibeam.App");
        foreach (var file in Directory.EnumerateFiles(app, "*.axaml", SearchOption.AllDirectories).Where(NotBuildOutput))
        {
            foreach (Match m in XamlTextRegex().Matches(File.ReadAllText(file)))
            {
                Add(WebUtility.HtmlDecode(m.Groups[1].Value));
            }
        }

        foreach (var file in Directory.EnumerateFiles(Path.Combine(app, "Remote"), "*.html"))
        {
            foreach (Match m in PageTextRegex().Matches(File.ReadAllText(file)))
            {
                if (m.Groups[1].Value != "lang")
                {
                    Add(m.Groups[1].Value);
                }
            }
        }

        var code = Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories)
            .Concat(LibraryProjects
                .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories)))
            .Where(NotBuildOutput);
        foreach (var file in code)
        {
            var source = File.ReadAllText(file);
            foreach (Match m in CodeTextRegex().Matches(source))
            {
                Add(m.Groups[1].Value);
            }

            if (Path.GetFileName(file) == "ShortcutsWindow.axaml.cs")
            {
                foreach (Match m in ShortcutRegex().Matches(source))
                {
                    Add(m.Groups[1].Value);
                }
            }
        }

        return texts;
    }

    private static bool NotBuildOutput(string path) =>
        !path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "obj" or "bin");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Cantibeam.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    // Attributes are always preceded by a space (or the indentation) in the views.
    [GeneratedRegex(@"[ ](?:Text|Content|Header|Title|ToolTip[.]Tip|PlaceholderText|Watermark|AutomationProperties[.]Name)=""([^""{][^""]*)""")]
    private static partial Regex XamlTextRegex();

    [GeneratedRegex(@"(?:Loc|CoreText)[.](?:T|F|N)[(]""([^""]*)""")]
    private static partial Regex CodeTextRegex();

    [GeneratedRegex(@"[(]""[^""]+"", ""([^""]+)""[)]")]
    private static partial Regex ShortcutRegex();

    [GeneratedRegex(@"[[][[]([^][]+)[]][]]")]
    private static partial Regex PageTextRegex();

    [GeneratedRegex(@"[{][^}]*[}]")]
    private static partial Regex PlaceholderRegex();
}
