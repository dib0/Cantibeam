using System.Text;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Settings;
using Cantibeam.Core;

namespace Cantibeam.Ai;

/// <summary>Translates song lyrics with the AI service.</summary>
public static class LyricsTranslator
{
    /// <summary>
    /// The instructions sent with the lyrics. {language}, {title} and {author} are filled in. Section titles
    /// must come back unchanged: translations are matched to the song's sequence by them.
    /// </summary>
    public const string DefaultPrompt =
        """
        You translate worship song lyrics into {language}, for projection during a church service. The song is "{title}" by {author}.

        Translate faithfully and naturally, so that the words read well and can be sung; keep each line close in length to the original.
        The lyrics are divided into sections separated by blank lines. Keep exactly the same sections in the same order, each with the same number of lines, and separate them with blank lines.
        A section can start with a title line such as "Verse 1", "Chorus" or "Bridge". Copy those title lines exactly as they are; do not translate them.

        Reply with the translated lyrics only, without an introduction, notes, quotation marks or other formatting.
        """;

    /// <summary>The instructions with the placeholders filled in.</summary>
    public static string BuildPrompt(string template, string language, string title, string author) =>
        (string.IsNullOrWhiteSpace(template) ? DefaultPrompt : template)
            .Replace("{language}", language.Trim(), StringComparison.Ordinal)
            .Replace("{title}", title.Trim(), StringComparison.Ordinal)
            .Replace("{author}", string.IsNullOrWhiteSpace(author) ? "an unknown author" : author.Trim(), StringComparison.Ordinal);

    /// <summary>
    /// The lyrics as sent: sections with their titles, without chord lines (a translation has no chords,
    /// and chord names would only confuse the model).
    /// </summary>
    public static string PrepareLyrics(string lyrics)
    {
        var builder = new StringBuilder();
        foreach (var section in LyricsParser.Parse(lyrics))
        {
            if (builder.Length > 0)
            {
                builder.Append("\n\n");
            }

            var lines = section.Title.Length > 0 ? section.Lines.Prepend(section.Title) : section.Lines;
            builder.AppendJoin('\n', lines.Select(l => l.TrimEnd()));
        }

        return builder.ToString();
    }

    /// <summary>The reply as lyrics: trimmed, without a Markdown code fence some models wrap around it.</summary>
    public static string CleanReply(string reply)
    {
        var text = reply.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = text.IndexOf('\n', StringComparison.Ordinal);
            text = firstLineEnd < 0 ? string.Empty : text[(firstLineEnd + 1)..];
            if (text.EndsWith("```", StringComparison.Ordinal))
            {
                text = text[..^3];
            }
        }

        return text.Trim();
    }

    public static async Task<string> TranslateAsync(AiConfig config, string promptTemplate, string lyrics, string language, string title, string author, CancellationToken cancellationToken = default)
    {
        var text = PrepareLyrics(lyrics);
        if (text.Length == 0)
        {
            throw new AiException(CoreText.T("The song has no lyrics to translate."));
        }

        var reply = await AiClient.CompleteAsync(config, BuildPrompt(promptTemplate, language, title, author), text, cancellationToken: cancellationToken).ConfigureAwait(false);
        var cleaned = CleanReply(reply);
        if (cleaned.Length == 0)
        {
            throw new AiException(CoreText.T("The AI service sent back no text."));
        }

        return KeepsSections(text, cleaned)
            ? cleaned
            : throw new AiException(CoreText.T("The translation lost the song's sections (such as Verse 1 and Chorus), so it was not added. Try again."));
    }

    /// <summary>
    /// True when every section title of the original is in the translation: the sequence finds a
    /// translation's sections by title, so a reply without them (or a chatty answer) would not project.
    /// </summary>
    public static bool KeepsSections(string original, string translation)
    {
        var translated = LyricsParser.Parse(translation)
            .Select(s => LyricsParser.SequenceKey(s.Title))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return LyricsParser.Parse(original)
            .Where(s => s.Title.Length > 0)
            .All(s => translated.Contains(LyricsParser.SequenceKey(s.Title)));
    }
}
