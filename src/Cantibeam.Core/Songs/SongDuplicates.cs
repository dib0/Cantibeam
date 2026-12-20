using System.Globalization;
using System.Text;
using Cantibeam.Core.Lyrics;

namespace Cantibeam.Core.Songs;

/// <summary>Why songs are taken for the same one.</summary>
public enum DuplicateReason
{
    /// <summary>The words are the same; case, punctuation, chords and section titles do not count.</summary>
    SameLyrics,

    /// <summary>They have the same CCLI number.</summary>
    SameCcli,

    /// <summary>Most of the words are the same.</summary>
    SimilarLyrics,
}

/// <summary>Songs of the library that are probably the same one, the most complete first.</summary>
public sealed record DuplicateSongs(DuplicateReason Reason, IReadOnlyList<Song> Songs);

/// <summary>Finds songs that are in the library more than once, and brings the details of copies together.</summary>
public static class SongDuplicates
{
    // How much of the words two songs must share, as a part of all their words together.
    private const double SimilarWords = 0.6;

    // With the same title less is enough: one of them may lack verses.
    private const double SameTitleWords = 0.5;

    // Words that so many songs have say nothing about two of them.
    private const int CommonPhrase = 300;

    /// <summary>The groups of songs that look like one song, by title.</summary>
    public static IReadOnlyList<DuplicateSongs> Find(IReadOnlyList<Song> songs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(songs);
        var words = songs.Select(s => Words(string.Join('\n', s.GetSections().SelectMany(p => p.Lines).Select(InlineFormat.Strip)))).ToList();
        var texts = words.Select(w => string.Join(' ', w)).ToList();
        var phrases = words.Select(Phrases).ToList();
        var titles = songs.Select(s => string.Join(' ', Words(s.Title))).ToList();
        var ccli = songs.Select(CcliNumber).ToList();
        var group = Enumerable.Range(0, songs.Count).ToArray();

        int Root(int i)
        {
            while (group[i] != i)
            {
                i = group[i] = group[group[i]];
            }

            return i;
        }

        void Join(int a, int b) => group[Root(b)] = Root(a);

        JoinEqual(texts);
        JoinEqual(ccli);

        // Pairs that share phrases, counted through an index: comparing every song with every other takes too long.
        var index = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var shared = new Dictionary<int, int>();
        for (var i = 0; i < songs.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            shared.Clear();
            foreach (var phrase in phrases[i])
            {
                if (!index.TryGetValue(phrase, out var with))
                {
                    index[phrase] = with = [];
                }

                if (with.Count <= CommonPhrase)
                {
                    foreach (var other in with)
                    {
                        shared[other] = shared.GetValueOrDefault(other) + 1;
                    }

                    with.Add(i);
                }
            }

            foreach (var (other, count) in shared)
            {
                if (count >= SimilarWords * (phrases[i].Count + phrases[other].Count - count))
                {
                    Join(other, i);
                }
            }
        }

        foreach (var same in Enumerable.Range(0, songs.Count).Where(i => titles[i].Length > 0).GroupBy(i => titles[i], StringComparer.Ordinal))
        {
            var list = same.ToList();
            for (var a = 0; a < list.Count; a++)
            {
                for (var b = a + 1; b < list.Count; b++)
                {
                    var (one, two) = (phrases[list[a]], phrases[list[b]]);
                    if (one.Count == 0 || two.Count == 0 || one.Count(two.Contains) >= SameTitleWords * Math.Min(one.Count, two.Count))
                    {
                        Join(list[a], list[b]);
                    }
                }
            }
        }

        return
        [
            .. Enumerable.Range(0, songs.Count).GroupBy(Root).Where(g => g.Count() > 1)
                .Select(g => new DuplicateSongs(
                    g.All(i => texts[i].Length > 0 && texts[i] == texts[g.Key]) ? DuplicateReason.SameLyrics
                        : g.All(i => ccli[i].Length > 0 && ccli[i] == ccli[g.Key]) ? DuplicateReason.SameCcli
                        : DuplicateReason.SimilarLyrics,
                    [.. g.Select(i => songs[i]).OrderByDescending(Details).ThenByDescending(s => s.Lyrics.Length).ThenByDescending(s => s.Modified)]))
                .OrderBy(g => g.Songs[0].Title, StringComparer.CurrentCultureIgnoreCase),
        ];

        void JoinEqual(List<string> keys)
        {
            foreach (var same in Enumerable.Range(0, songs.Count).Where(i => keys[i].Length > 0).GroupBy(i => keys[i], StringComparer.Ordinal))
            {
                foreach (var other in same.Skip(1))
                {
                    Join(same.First(), other);
                }
            }
        }
    }

    /// <summary>
    /// Fills in what <paramref name="song"/> lacks and its copies have: the author, copyright, numbers, notes and
    /// translations. What it has stays. Returns whether anything changed.
    /// </summary>
    public static bool FillMissing(Song song, IEnumerable<Song> copies)
    {
        ArgumentNullException.ThrowIfNull(song);
        ArgumentNullException.ThrowIfNull(copies);
        var changed = false;
        foreach (var copy in copies)
        {
            song.Author = Pick(song.Author, copy.Author);
            song.Ccli = Pick(song.Ccli, copy.Ccli);
            song.Copyright = Pick(song.Copyright, copy.Copyright);
            song.Year = Pick(song.Year, copy.Year);
            song.Publisher = Pick(song.Publisher, copy.Publisher);
            song.Notes = Pick(song.Notes, copy.Notes);
            if (song.Reference.Length == 0 && copy.Reference.Length > 0)
            {
                (song.SongBook, song.SongNumber, changed) = (copy.SongBook, copy.SongNumber, true);
            }

            // A translation goes part by part, so it only fits a song with the same parts.
            if (copy.GetSections().Count == song.GetSections().Count)
            {
                foreach (var (language, text) in copy.Translations.Where(t => !string.IsNullOrWhiteSpace(t.Value)))
                {
                    changed |= song.Translations.TryAdd(language, text);
                }
            }
        }

        return changed;

        string Pick(string own, string other)
        {
            if (!string.IsNullOrWhiteSpace(own) || string.IsNullOrWhiteSpace(other))
            {
                return own;
            }

            changed = true;
            return other;
        }
    }

    private static int Details(Song s) =>
        new[] { s.Author, s.Ccli, s.Copyright, s.Year, s.Publisher, s.Key, s.SongBook, s.SongNumber, s.Sequence, s.Notes }.Count(v => !string.IsNullOrWhiteSpace(v)) + s.Translations.Count;

    private static string CcliNumber(Song song)
    {
        var digits = new string([.. song.Ccli.Where(char.IsAsciiDigit)]).TrimStart('0');
        return digits.Length >= 3 ? digits : string.Empty;
    }

    // Lower case words without accents and punctuation. Chinese, Japanese and Korean have no spaces: each character is a word.
    private static List<string> Words(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || c is '\'' or '\u2019')
            {
                continue;
            }

            var alone = c >= '\u2E80' && char.IsLetter(c);
            if (alone || !char.IsLetterOrDigit(c))
            {
                End();
            }

            if (char.IsLetterOrDigit(c))
            {
                word.Append(char.ToLowerInvariant(c));
            }

            if (alone)
            {
                End();
            }
        }

        End();
        return words;

        void End()
        {
            if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }
    }

    // Every three words in a row: a repeated chorus counts once, and words in common by chance do not count.
    private static HashSet<string> Phrases(List<string> words) =>
        words.Count is 1 or 2
            ? [string.Join(' ', words)]
            : [.. Enumerable.Range(0, Math.Max(0, words.Count - 2)).Select(i => $"{words[i]} {words[i + 1]} {words[i + 2]}")];
}
