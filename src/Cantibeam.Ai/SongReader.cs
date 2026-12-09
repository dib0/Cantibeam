using System.Text.Json;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;
using Cantibeam.Core;

namespace Cantibeam.Ai;

/// <summary>Reads a song from pictures, such as photos of a songbook page or the pages of a PDF.</summary>
public static class SongReader
{
    /// <summary>At most this many pictures are sent for one song.</summary>
    public const int MaxImages = 6;

    public const string Instructions =
        """
        You read worship songs from pictures for projection software. The pictures show one song: a songbook page, sheet music, a lyrics sheet or a photo of a screen. Several pictures are pages of the same song, in order.
        Write out the words as they are printed. Do not translate, correct or complete them.
        Divide the lyrics into sections separated by a blank line. Start each section with an English title line: "Verse 1", "Verse 2", ..., "Pre-chorus", "Chorus", "Bridge", "Intro", "Tag", "Outro" or "Ending".
        Leave out chords, music notation, page numbers and headers. In sheet music where several verses are printed under the same notes, write each verse out as a section of its own.
        Fill in the author, copyright line and CCLI song number only when they are printed; otherwise leave them empty. Never guess them.
        Reply with JSON only, in this form:
        {"title": "", "author": "", "copyright": "", "ccli": "", "lyrics": "Verse 1\nFirst line\nSecond line\n\nChorus\n..."}
        If the pictures do not show song lyrics, reply {"error": "a short explanation"}.
        """;

    public static async Task<Song> ReadAsync(AiConfig config, IReadOnlyList<AiImage> images, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(images);
        if (images.Count == 0)
        {
            throw new AiException(CoreText.T("Choose at least one picture or PDF."));
        }

        var reply = await AiClient.CompleteAsync(config, Instructions, "Read the song in these pictures.", [.. images.Take(MaxImages)], cancellationToken).ConfigureAwait(false);
        return ToSong(AiClient.ParseJsonObject(reply));
    }

    public static Song ToSong(JsonElement reply)
    {
        var error = AiClient.GetString(reply, "error");
        var lyrics = AiClient.GetString(reply, "lyrics").Replace("\r\n", "\n", StringComparison.Ordinal);
        if (lyrics.Length == 0)
        {
            throw new AiException(error.Length > 0
                ? CoreText.F("No song was found in the pictures: {0}", error)
                : CoreText.T("No song was found in the pictures."));
        }

        var title = AiClient.GetString(reply, "title");
        return new Song
        {
            Title = title.Length > 0 ? title : lyrics.Split('\n').Skip(1).FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? string.Empty,
            Author = AiClient.GetString(reply, "author"),
            Copyright = AiClient.GetString(reply, "copyright"),
            Ccli = AiClient.GetString(reply, "ccli"),
            Lyrics = lyrics.Trim(),
        };
    }
}
