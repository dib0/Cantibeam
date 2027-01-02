using System.Globalization;
using System.Text.Json;
using System.Text;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Settings;
using Cantibeam.Core;

namespace Cantibeam.Ai;

/// <summary>Lyrics divided into titled sections, with a suggested sequence.</summary>
public sealed record DetectedSections(string Lyrics, string Sequence, int SectionCount);

/// <summary>
/// Divides lyrics into titled sections (Verse 1, Chorus, ...) and suggests a sequence. The AI only says where
/// each section starts and what it is called; the lyrics themselves are rebuilt here from the original lines,
/// so no word can be changed, lost or made up.
/// </summary>
public static class SectionDetector
{
    public const string Instructions =
        """
        You divide worship song lyrics into sections for projection software.
        You get the lines of a song, numbered. Some lines may be chord lines (such as "G  D/F#  Em"); they belong to the lyric line below them. Text in braces, such as {softly}, is a note for the operator, not part of the lyrics.
        Decide where each section (verse, chorus, bridge, ...) starts, and give it a title. Use only these English titles: "Verse 1", "Verse 2", ... "Pre-chorus", "Chorus" (or "Chorus 2" for a different chorus), "Bridge", "Intro", "Interlude", "Tag", "Outro", "Ending".
        Text that is repeated, such as a chorus written out more than once, gets the same title each time it appears.
        Also suggest the order in which the sections are sung, as a sequence of short keys: V1, V2, ... for verses, C (C2) for choruses, P for the pre-chorus, B for the bridge, I for intro, T for tag, O for outro, E for ending. For example: V1 C V2 C B C. Use only sections that exist.
        Reply with JSON only, in this form:
        {"sections": [{"title": "Verse 1", "start": 1}, {"title": "Chorus", "start": 5}], "sequence": "V1 C V2 C"}
        "start" is the number of the first line of the section. The first section starts at line 1, and sections are in line order.
        """;

    /// <summary>
    /// The lines that are sent, numbered: lyric and chord lines, without blank lines and old section titles.
    /// Only a line that opens a block and holds nothing but a title is dropped, so a lyric line that
    /// starts with a section word ("Ending all our sorrow") is kept.
    /// </summary>
    public static IReadOnlyList<string> ContentLines(string lyrics)
    {
        var result = new List<string>();
        var blockStart = true;
        foreach (var line in LyricsComments.OnOneLine(lyrics.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')).Split('\n'))
        {
            if (line.Trim().Length == 0)
            {
                blockStart = true;
                continue;
            }

            if (LyricsComments.IsCommentLine(line))
            {
                result.Add(line.TrimEnd()); // The title can still come after it.
                continue;
            }

            if (!(blockStart && LineTypeChecker.IsBareTitle(LyricsComments.Bare(line))))
            {
                result.Add(line.TrimEnd());
            }
            else if (LyricsComments.Only(line) is { Length: > 0 } comments)
            {
                result.Add(comments);
            }

            blockStart = false;
        }

        return result;
    }

    public static string NumberedText(IReadOnlyList<string> lines)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < lines.Count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"{i + 1}: {lines[i]}\n");
        }

        return builder.ToString();
    }

    public static async Task<DetectedSections> DetectAsync(AiConfig config, string lyrics, CancellationToken cancellationToken = default)
    {
        var lines = ContentLines(lyrics);
        if (lines.Count == 0)
        {
            throw new AiException(CoreText.T("The song has no lyrics to divide into sections."));
        }

        var reply = await AiClient.CompleteAsync(config.Light(), Instructions, NumberedText(lines), cancellationToken: cancellationToken).ConfigureAwait(false);
        return Apply(lines, AiClient.ParseJsonObject(reply));
    }

    /// <summary>Rebuilds the lyrics from <paramref name="lines"/> with the sections in <paramref name="reply"/>.</summary>
    public static DetectedSections Apply(IReadOnlyList<string> lines, JsonElement reply)
    {
        var starts = new SortedDictionary<int, string>();
        if (reply.TryGetProperty("sections", out var sections) && sections.ValueKind == JsonValueKind.Array)
        {
            foreach (var section in sections.EnumerateArray())
            {
                if (section.ValueKind != JsonValueKind.Object || !section.TryGetProperty("start", out var startValue) || !startValue.TryGetInt32(out var start))
                {
                    continue;
                }

                var title = AiClient.GetString(section, "title");
                var index = start - 1;
                if (index < 0 || index >= lines.Count || title.Length == 0)
                {
                    continue;
                }

                // A chord line belongs with the lyric line below it: start the section at the chords.
                if (index > 0 && LineTypeChecker.GetLineType(LyricsComments.Bare(lines[index - 1])) == LineType.Chords && !starts.ContainsKey(index - 1))
                {
                    index--;
                }

                starts.TryAdd(index, NormaliseTitle(title));
            }
        }

        if (starts.Count == 0)
        {
            throw new AiException(CoreText.T("The AI service's answer could not be read."));
        }

        if (!starts.ContainsKey(0) && lines.FirstOrDefault(l => !LyricsComments.IsCommentLine(l)) is { } first && LineTypeChecker.IsTitle(LyricsComments.Bare(first)))
        {
            // Untitled lines before the first section would open with a line the parser takes for a title.
            starts[0] = "Verse";
        }

        var builder = new StringBuilder();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var boundaries = starts.Keys.ToList();
        if (boundaries[0] > 0)
        {
            // Lines before the first section the AI named stay as an untitled section.
            builder.AppendJoin('\n', lines.Take(boundaries[0])).Append("\n\n");
        }

        for (var i = 0; i < boundaries.Count; i++)
        {
            var from = boundaries[i];
            var to = i + 1 < boundaries.Count ? boundaries[i + 1] : lines.Count;
            var title = starts[from];
            keys.Add(LyricsParser.SequenceKey(title));
            builder.Append(title).Append('\n').AppendJoin('\n', lines.Skip(from).Take(to - from));
            if (i + 1 < boundaries.Count)
            {
                builder.Append("\n\n");
            }
        }

        var sequence = string.Join(' ', AiClient.GetString(reply, "sequence")
            .Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Where(keys.Contains));
        return new DetectedSections(builder.ToString(), sequence, boundaries.Count);
    }

    // The title must be recognised as a title line, or it would be projected as a lyric.
    private static string NormaliseTitle(string title)
    {
        var clean = string.Join(' ', title.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return LineTypeChecker.IsTitle(clean) ? clean : "Verse";
    }
}
