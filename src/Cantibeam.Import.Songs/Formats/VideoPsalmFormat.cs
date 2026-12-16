using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cantibeam.Core;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>
/// VideoPsalm song books (.json, exported from VideoPsalm). The file looks like JSON but has unquoted keys and
/// line breaks inside strings, so it is made into real JSON first. Each song keeps its title, authors,
/// copyright, CCLI number and memos; its verses become Verse 1, Verse 2..., with [chords] kept above the words.
/// </summary>
public sealed partial class VideoPsalmFormat : FileSongFormat
{
    public override string Key => "videopsalm";

    public override string Name => "VideoPsalm";

    public override string Hint => CoreText.T("Pick one or more VideoPsalm song books exported as .json files.");

    public override IReadOnlyList<string> Patterns { get; } = ["*.json"];

    private static readonly string[] Memos = ["Memo1", "Memo2", "Memo3"];

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Markup();

    protected override async Task<IReadOnlyList<Song>> ReadFileAsync(string path, CancellationToken cancellationToken) =>
        Parse(await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken).ConfigureAwait(false));

    public static IReadOnlyList<Song> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(ToJson(text), new JsonDocumentOptions { AllowTrailingCommas = true, MaxDepth = 16 });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(CoreText.T("This is not a VideoPsalm song book."), ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Songs", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException(CoreText.T("This is not a VideoPsalm song book."));
            }

            var book = Text(root, "Text");
            var songs = new List<Song>();
            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var author = Text(entry, "Author");
                var composer = Text(entry, "Composer");
                var song = new Song
                {
                    Title = Text(entry, "Text"),
                    Author = composer.Length == 0 || string.Equals(author, composer, StringComparison.Ordinal) ? author
                        : author.Length == 0 ? composer
                        : $"{author}, {composer}",
                    Copyright = Text(entry, "Copyright").ReplaceLineEndings(" "),
                    Ccli = Text(entry, "CCLI"),
                    SongBook = book,
                    Notes = string.Join('\n', Memos.Select(m => Text(entry, m)).Where(m => m.Length > 0)),
                };

                var verses = new List<(string Title, IEnumerable<string> Lines)>();
                if (entry.TryGetProperty("Verses", out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var verse in items.EnumerateArray())
                    {
                        var words = verse.ValueKind == JsonValueKind.Object ? Markup().Replace(Text(verse, "Text"), string.Empty) : string.Empty;
                        if (words.Trim().Length > 0)
                        {
                            var lines = words.ReplaceLineEndings("\n").Split('\n');
                            verses.Add(("Verse " + (verses.Count + 1).ToString(CultureInfo.InvariantCulture), InlineChords.ToChordLines(lines).ToList()));
                        }
                    }
                }

                song.Lyrics = ImportText.JoinSections(verses);
                songs.Add(song);
            }

            return songs;
        }
    }

    /// <summary>
    /// Makes VideoPsalm's file real JSON: bare words outside strings (the keys, numbers and true/false) are put in
    /// quotes, line breaks inside strings become \n, and other control characters become spaces.
    /// </summary>
    internal static string ToJson(string text)
    {
        var json = new StringBuilder(text.Length + (text.Length / 8));
        var inString = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < text.Length)
                {
                    json.Append(c).Append(text[++i]);
                }
                else if (c == '"')
                {
                    inString = false;
                    json.Append(c);
                }
                else if (c == '\n')
                {
                    json.Append("\\n");
                }
                else if (c == '\r')
                {
                    // dropped: \r\n inside a string is one line break
                }
                else
                {
                    json.Append(c < ' ' ? ' ' : c);
                }
            }
            else if (c == '"')
            {
                inString = true;
                json.Append(c);
            }
            else if (char.IsLetterOrDigit(c) || c is '-' or '_' or '.')
            {
                var start = i;
                while (i + 1 < text.Length && (char.IsLetterOrDigit(text[i + 1]) || text[i + 1] is '_' or '.'))
                {
                    i++;
                }

                json.Append('"').Append(text, start, i - start + 1).Append('"');
            }
            else
            {
                json.Append(c < ' ' ? ' ' : c);
            }
        }

        return json.ToString().Trim().TrimStart('﻿');
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? string.Empty : string.Empty;
}
