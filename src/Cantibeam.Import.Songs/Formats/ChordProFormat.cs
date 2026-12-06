using Cantibeam.Core;
using System.Text.RegularExpressions;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>
/// ChordPro files (chordpro.org): {title:}, {artist:}, {key:} and the other meta directives,
/// verse/chorus/bridge environments, {comment:} section labels, {chorus} repeats and inline [chords].
/// A file may hold several songs separated by {new_song}.
/// </summary>
public sealed partial class ChordProFormat : FileSongFormat
{
    public override string Key => "chordpro";

    public override string Name => "ChordPro";

    public override string Hint => CoreText.T("Pick one or more ChordPro files (.cho, .chordpro, .chopro, .crd).");

    public override IReadOnlyList<string> Patterns { get; } = ["*.cho", "*.chordpro", "*.chopro", "*.crd", "*.txt"];

    [GeneratedRegex(@"^\{\s*([a-zA-Z_]+)\s*(?:[:\s]\s*(.*?))?\s*\}\s*$")]
    private static partial Regex Directive();

    protected override async Task<IReadOnlyList<Song>> ReadFileAsync(string path, CancellationToken cancellationToken) =>
        Parse(await ImportText.ReadAsync(path, cancellationToken).ConfigureAwait(false));

    public static IReadOnlyList<Song> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var songs = new List<Song>();
        var parser = new Parser();
        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var match = Directive().Match(line.Trim());
            if (!match.Success)
            {
                parser.Text(line);
                continue;
            }

            var name = match.Groups[1].Value.ToLowerInvariant();
            var value = match.Groups[2].Value.Trim();
            if (name is "new_song" or "ns")
            {
                if (parser.Finish() is { } song)
                {
                    songs.Add(song);
                }

                parser = new Parser();
                continue;
            }

            parser.Directive(name, value);
        }

        if (parser.Finish() is { } last)
        {
            songs.Add(last);
        }

        return songs;
    }

    private sealed class Parser
    {
        private readonly Song _song = new();
        private readonly List<(string Title, List<string> Lines)> _sections = [];
        private readonly List<string> _order = [];
        private (string Title, List<string> Lines)? _current;
        private string? _environment;
        private bool _skipping;
        private bool _repeatsUsed;
        private int _verses;
        private string? _lastChorus;

        public void Directive(string name, string value)
        {
            switch (name)
            {
                case "title" or "t":
                    _song.Title = value;
                    break;
                case "subtitle" or "st" when _song.Author.Length == 0:
                case "artist" or "composer" or "lyricist":
                    _song.Author = _song.Author.Length == 0 ? value : _song.Author.Contains(value, StringComparison.OrdinalIgnoreCase) ? _song.Author : $"{_song.Author}, {value}";
                    break;
                case "copyright":
                    _song.Copyright = value;
                    break;
                case "ccli":
                    _song.Ccli = value;
                    break;
                case "key":
                    _song.Key = value;
                    break;
                case "capo":
                    _song.Capo = value;
                    break;
                case "year":
                    _song.Year = value;
                    break;
                case "comment" or "c" or "comment_italic" or "ci" or "comment_box" or "cb" or "highlight":
                    // A label starting a block names the section; anywhere else it starts a new one.
                    if (_environment is null || _current is not { Lines.Count: > 0 })
                    {
                        Close();
                        _current = (value, []);
                    }

                    break;
                case "start_of_chorus" or "soc":
                    Start(value.Length > 0 ? value : "Chorus", "chorus");
                    break;
                case "start_of_verse" or "sov":
                    Start(value, "verse");
                    break;
                case "start_of_bridge" or "sob":
                    Start(value.Length > 0 ? value : "Bridge", "bridge");
                    break;
                case "end_of_chorus" or "eoc" or "end_of_verse" or "eov" or "end_of_bridge" or "eob":
                    Close();
                    _environment = null;
                    break;
                case "start_of_tab" or "sot" or "start_of_grid" or "sog" or "start_of_abc" or "start_of_ly":
                    Close();
                    _skipping = true;
                    break;
                case "end_of_tab" or "eot" or "end_of_grid" or "eog" or "end_of_abc" or "end_of_ly":
                    _skipping = false;
                    break;
                case "chorus":
                    // Repeat the last chorus: only the order changes.
                    Close();
                    if (_lastChorus is not null)
                    {
                        _order.Add(_lastChorus);
                        _repeatsUsed = true;
                    }

                    break;
            }
        }

        public void Text(string line)
        {
            if (_skipping)
            {
                return;
            }

            if (line.Trim().Length == 0)
            {
                if (_environment is null)
                {
                    Close();
                }
                else if (_current is { Lines.Count: > 0 } open)
                {
                    open.Lines.Add(string.Empty);
                }

                return;
            }

            _current ??= (string.Empty, []);
            _current.Value.Lines.Add(line);
        }

        public Song? Finish()
        {
            Close();
            if (_sections.Count == 0)
            {
                return null;
            }

            _song.Lyrics = ImportText.JoinSections(_sections.Select(s => (s.Title, InlineChords.ToChordLines(s.Lines))));
            if (_repeatsUsed)
            {
                _song.Sequence = string.Join(' ', _order.Select(LyricsParser.SequenceKey));
            }

            return _song;
        }

        private void Start(string title, string environment)
        {
            Close();
            _environment = environment;
            _current = (title, []);
        }

        private void Close()
        {
            if (_current is not { } section)
            {
                return;
            }

            _current = null;
            if (section.Lines.All(string.IsNullOrWhiteSpace))
            {
                return;
            }

            var title = section.Title;
            if (title.Length == 0)
            {
                title = _environment == "chorus" ? "Chorus" : $"Verse {++_verses}";
            }

            // Two choruses with the same name would collide in the order; number the later ones.
            var existing = _sections.Count(s => string.Equals(s.Title, title, StringComparison.OrdinalIgnoreCase) || s.Title.StartsWith(title + " ", StringComparison.OrdinalIgnoreCase));
            if (existing > 0 && !char.IsDigit(title[^1]))
            {
                title = $"{title} {existing + 1}";
            }

            _sections.Add((title, section.Lines));
            _order.Add(title);
            if (_environment == "chorus" || title.StartsWith("Chorus", StringComparison.OrdinalIgnoreCase))
            {
                _lastChorus = title;
            }
        }
    }
}
