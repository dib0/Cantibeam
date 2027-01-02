using System.Globalization;
using System.Text;

namespace Cantibeam.Core.Lyrics;

/// <summary>
/// Follows a congregation through one slide of a song by the words a speech recogniser hears, and says when it is
/// time for the next slide. It expects little of the recogniser: sung words are often missed or misheard, so it
/// only needs some of the words, in order. Two things move it on: the singing reached the end of the slide (a few
/// words before it, so the next words are on the screen when they are needed), or the first words of the next slide
/// are heard while this one is not being sung.
/// </summary>
public sealed class LyricsFollower
{
    /// <summary>How many words ahead of the place it is at a heard word may be: the words in between were missed.</summary>
    public const int Skip = 3;

    /// <summary>The words before the end of the slide at which the next one is shown.</summary>
    public const int Lead = 2;

    /// <summary>The words at the start of the next slide that, heard one after the other, mean the singing is there already.</summary>
    public const int Ahead = 3;

    private readonly string[] _words;
    private readonly string[] _next;
    private int _at;
    private int _matched;
    private int _nextAt;
    private bool _nextOnly;

    /// <param name="lines">The lines of the slide on the screen.</param>
    /// <param name="nextLines">The lines of the slide after it; null or empty when it is the last.</param>
    public LyricsFollower(IEnumerable<string> lines, IEnumerable<string>? nextLines)
    {
        _words = [.. Words(lines)];
        _next = [.. Words(nextLines ?? [])];
    }

    /// <summary>True when there is something to follow and a slide to go to.</summary>
    public bool CanFollow => _words.Length > 0 && _next.Length > 0;

    /// <summary>The words a recogniser has to know to follow this slide: those of this slide and of the next.</summary>
    public IReadOnlyCollection<string> Vocabulary => [.. _words.Concat(_next).Distinct(StringComparer.Ordinal)];

    /// <summary>How far the singing is in the slide, from 0 to 1.</summary>
    public double Progress => _words.Length == 0 ? 0 : _at < 0 ? 1 : (double)_at / _words.Length;

    /// <summary>
    /// Takes in the words heard since the last call, in the order they were heard. True when it is time for the
    /// next slide; after that it says nothing more.
    /// </summary>
    public bool Hear(IEnumerable<string> heard)
    {
        ArgumentNullException.ThrowIfNull(heard);
        if (!CanFollow || _at < 0)
        {
            return false;
        }

        foreach (var word in Words(heard))
        {
            var found = -1;
            for (var i = _at; i < Math.Min(_words.Length, _at + Skip); i++)
            {
                if (_words[i] == word)
                {
                    found = i;
                    break;
                }
            }

            if (found >= 0)
            {
                _at = found + 1;
                _matched++;
            }

            // The start of the next slide is followed beside this one: a word may belong to both. It only counts
            // when at least one of its words was no word of this slide at that place, or a line that both slides
            // share would move it on too early.
            if (_nextAt > 0 && _nextAt < _next.Length && _next[_nextAt] == word)
            {
                _nextAt++;
                _nextOnly |= found < 0;
            }
            else
            {
                _nextAt = _next[0] == word ? 1 : 0;
                _nextOnly = _nextAt == 1 && found < 0;
            }

            // Short slides are shown to their last word; on longer ones the next slide comes just before it is needed.
            var end = _words.Length - (_words.Length >= 6 ? Lead : 0);
            if ((_at >= end && _matched * 2 >= end) || (_nextOnly && _nextAt >= Math.Min(Ahead, _next.Length)))
            {
                _at = -1;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The words of some text as a recogniser gives them: lower case, without punctuation. Apostrophes inside a
    /// word stay ("don't"), as do accents.
    /// </summary>
    public static IEnumerable<string> Words(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var word = new StringBuilder();
        foreach (var line in lines)
        {
            foreach (var c in (line ?? string.Empty).Normalize(NormalizationForm.FormC))
            {
                if (char.IsLetterOrDigit(c) || (c is '\'' or '\u2019' && word.Length > 0))
                {
                    word.Append(c == '\u2019' ? '\'' : char.ToLower(c, CultureInfo.InvariantCulture));
                }
                else if (word.Length > 0)
                {
                    yield return word.ToString().TrimEnd('\'');
                    word.Clear();
                }
            }

            if (word.Length > 0)
            {
                yield return word.ToString().TrimEnd('\'');
                word.Clear();
            }
        }
    }
}
