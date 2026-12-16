using Cantibeam.Core;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Cantibeam.Core.Songs;

namespace Cantibeam.Import.Songs;

/// <summary>A song read from another program, with a stable id so importing again updates it.</summary>
public sealed record ImportedSong(Song Song, string SourceId);

public sealed record SongReadResult(IReadOnlyList<ImportedSong> Songs, IReadOnlyList<string> Warnings);

/// <summary>What the user picks for a format: song files, one database file, or a program's data folder.</summary>
public enum ImportSource
{
    Files,
    DatabaseFile,
    Folder,

    /// <summary>An online account: the two "paths" passed to ReadAsync are the user name or ID and the secret.</summary>
    Account,
}

/// <summary>Reads songs exported by, or stored by, another projection or song program.</summary>
public interface ISongFormat
{
    /// <summary>Stable key stored with imported songs; never shown.</summary>
    string Key { get; }

    string Name { get; }

    /// <summary>One sentence telling the user what to pick.</summary>
    string Hint { get; }

    ImportSource Source { get; }

    /// <summary>File patterns such as "*.xml" for the file picker.</summary>
    IReadOnlyList<string> Patterns { get; }

    Task<SongReadResult> ReadAsync(IReadOnlyList<string> paths, IProgress<int>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>All supported formats, in the order shown to the user.</summary>
public static class SongFormats
{
    public static IReadOnlyList<ISongFormat> All { get; } =
    [
        new Formats.OpenLyricsFormat(),
        new Formats.OpenLpFormat(),
        new Formats.EasyWorshipFormat(),
        new Formats.ProPresenterFormat(),
        new Formats.ChordProFormat(),
        new Formats.SongSelectFormat(),
        new Formats.SongBeamerFormat(),
        new Formats.OpenSongFormat(),
        new Formats.VideoPsalmFormat(),
        new Formats.ZionWorxFormat(),
        new Formats.QueleaSongPackFormat(),
        new Formats.PlanningCenterFormat(),
        new Formats.PlainTextFormat(),
    ];
}

/// <summary>Base for formats that read one song per file.</summary>
public abstract class FileSongFormat : ISongFormat
{
    /// <summary>What lists and screen readers show for this format.</summary>
    public override string ToString() => Name;

    /// <summary>Song files larger than this are skipped: no real song comes near it.</summary>
    protected const long MaxFileBytes = 4 * 1024 * 1024;

    public abstract string Key { get; }

    public abstract string Name { get; }

    public abstract string Hint { get; }

    public ImportSource Source => ImportSource.Files;

    public abstract IReadOnlyList<string> Patterns { get; }

    public async Task<SongReadResult> ReadAsync(IReadOnlyList<string> paths, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var songs = new List<ImportedSong>();
        var warnings = new List<string>();
        var done = 0;
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            try
            {
                var info = new FileInfo(path);
                if (info.Length > MaxFileBytes)
                {
                    warnings.Add(CoreText.F("{0}: skipped, the file is too large for a song.", name));
                    continue;
                }

                var read = 0;
                foreach (var song in await ReadFileAsync(path, cancellationToken).ConfigureAwait(false))
                {
                    if (string.IsNullOrWhiteSpace(song.Title))
                    {
                        song.Title = Path.GetFileNameWithoutExtension(path);
                    }

                    if (string.IsNullOrWhiteSpace(song.Lyrics))
                    {
                        warnings.Add(CoreText.F("{0}: “{1}” has no lyrics and was skipped.", name, song.Title));
                        continue;
                    }

                    songs.Add(new ImportedSong(song, $"{Path.GetFullPath(path)}#{read++}"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or InvalidDataException or FormatException or DecoderFallbackException)
            {
                warnings.Add($"{name}: {ex.Message}");
            }

            progress?.Report(++done);
        }

        return new SongReadResult(songs, warnings);
    }

    protected abstract Task<IReadOnlyList<Song>> ReadFileAsync(string path, CancellationToken cancellationToken);
}

/// <summary>Helpers shared by the formats.</summary>
internal static class ImportText
{
    private static readonly Lazy<Encoding> Windows1252 = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    });

    /// <summary>
    /// Reads a text file in UTF-8 (with or without BOM) or UTF-16 with BOM; anything that is not valid
    /// UTF-8 is read as Windows-1252, the usual encoding of older song files.
    /// </summary>
    public static async Task<string> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return Decode(bytes);
    }

    public static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Windows1252.Value.GetString(bytes);
        }
    }

    /// <summary>Loads XML with DTDs and external entities disabled.</summary>
    public static XDocument LoadXml(Stream stream)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 64L * 1024 * 1024,
            IgnoreComments = true,
        };
        using var reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    public static async Task<XDocument> LoadXmlAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        using var stream = new MemoryStream(bytes, writable: false);
        return LoadXml(stream);
    }

    /// <summary>Joins sections into Quelea-format lyrics: a title line, the lines, a blank line between sections.</summary>
    public static string JoinSections(IEnumerable<(string Title, IEnumerable<string> Lines)> sections)
    {
        var builder = new StringBuilder();
        foreach (var (title, lines) in sections)
        {
            var body = lines.Select(l => l.TrimEnd()).ToList();
            while (body.Count > 0 && body[^1].Length == 0)
            {
                body.RemoveAt(body.Count - 1);
            }

            while (body.Count > 0 && body[0].Length == 0)
            {
                body.RemoveAt(0);
            }

            if (body.Count == 0)
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append("\n\n");
            }

            if (!string.IsNullOrWhiteSpace(title))
            {
                // Mark custom names so they are always read back as a title.
                var name = title.Trim();
                builder.Append(Core.Lyrics.LineTypeChecker.IsTitle(name) ? name : name + "//title").Append('\n');
            }

            // A blank line inside a section would split it; keep the spacing with a non-breaking line.
            builder.AppendJoin('\n', body.Select(l => l.Length == 0 ? "<>" : l));
        }

        return builder.ToString();
    }

    /// <summary>
    /// The section name for a type code used by OpenLyrics and OpenLP: v1 is "Verse 1", c is "Chorus".
    /// </summary>
    public static string SectionName(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        code = code.Trim();
        var letters = new string([.. code.TakeWhile(char.IsLetter)]);
        var rest = code[letters.Length..].Trim();
        var name = letters.ToLowerInvariant() switch
        {
            "v" => "Verse",
            "c" => "Chorus",
            "b" => "Bridge",
            "p" => "Pre-Chorus",
            "i" => "Intro",
            "e" => "Ending",
            "o" => "Other",
            "t" => "Tag",
            _ => null,
        };
        if (name is null)
        {
            return code;
        }

        // Number suffixes like "1a" keep their letter: "Verse 1a".
        return rest.Length == 0 ? name : $"{name} {rest}";
    }

    /// <summary>Converts an OpenLyrics/OpenLP verse order ("v1 c1 v2 c1") to a Cantibeam sequence ("V1 C1 V2 C1").</summary>
    public static string Sequence(string? order, IReadOnlyDictionary<string, string> codeToTitle)
    {
        if (string.IsNullOrWhiteSpace(order))
        {
            return string.Empty;
        }

        var tokens = new List<string>();
        foreach (var code in order.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            var title = codeToTitle.TryGetValue(code, out var t) ? t
                : codeToTitle.TryGetValue(code + "1", out t) ? t
                : null;
            if (title is not null)
            {
                tokens.Add(Core.Lyrics.LyricsParser.SequenceKey(title));
            }
        }

        return string.Join(' ', tokens);
    }
}
