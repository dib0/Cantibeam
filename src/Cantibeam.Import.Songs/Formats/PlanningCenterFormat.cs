using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cantibeam.Core;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>
/// Songs from a church's Planning Center Services account, through Planning Center's official API.
/// The user signs in with a personal access token (an application ID and a secret) made at
/// api.planningcenteronline.com/oauth/applications; it is used for this import only and never stored.
/// Each song brings its title, author, copyright, CCLI number and its first arrangement's chord chart
/// or lyrics, with the arrangement's section order as the sequence.
/// </summary>
public sealed partial class PlanningCenterFormat(Func<HttpMessageHandler>? handlerFactory = null) : ISongFormat
{
    /// <summary>What lists and screen readers show for this format.</summary>
    public override string ToString() => Name;

    /// <summary>Where personal access tokens are made.</summary>
    public const string TokenPage = "https://api.planningcenteronline.com/oauth/applications";

    private const string ApiBase = "https://api.planningcenteronline.com/services/v2/";
    private const int MaxSongs = 20000;

    public string Key => "planningcenter";

    public string Name => "Planning Center";

    public string Hint => CoreText.F("Sign in with a personal access token: make one at {0} and enter its application ID and secret. They are used for this import only and not saved.", TokenPage);

    public ImportSource Source => ImportSource.Account;

    public IReadOnlyList<string> Patterns { get; } = [];

    /// <summary>For this format the two "paths" are the application ID and the secret.</summary>
    public async Task<SongReadResult> ReadAsync(IReadOnlyList<string> paths, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count != 2 || string.IsNullOrWhiteSpace(paths[0]) || string.IsNullOrWhiteSpace(paths[1]))
        {
            throw new InvalidDataException(CoreText.T("Enter the application ID and the secret of a Planning Center personal access token."));
        }

        using var http = CreateClient(handlerFactory, paths[0], paths[1]);

        var songs = new List<ImportedSong>();
        var warnings = new List<string>();
        string? next = "songs?per_page=100&order=title";
        while (next is not null && songs.Count < MaxSongs)
        {
            using var page = await GetJsonAsync(http, next, cancellationToken).ConfigureAwait(false);
            next = page.RootElement.TryGetProperty("links", out var links) && links.TryGetProperty("next", out var n) && n.ValueKind == JsonValueKind.String
                ? n.GetString()
                : null;
            foreach (var item in Data(page.RootElement))
            {
                var id = item.TryGetProperty("id", out var idValue) ? idValue.GetString() : null;
                if (string.IsNullOrEmpty(id) || !item.TryGetProperty("attributes", out var attributes))
                {
                    continue;
                }

                var song = new Song
                {
                    Title = Text(attributes, "title"),
                    Author = Text(attributes, "author"),
                    Copyright = Text(attributes, "copyright"),
                    Ccli = Text(attributes, "ccli_number"),
                };
                if (song.Title.Length == 0)
                {
                    continue;
                }

                using var arrangements = await GetJsonAsync(http, $"songs/{Uri.EscapeDataString(id)}/arrangements?per_page=25", cancellationToken).ConfigureAwait(false);
                var arrangement = Data(arrangements.RootElement)
                    .Select(a => a.TryGetProperty("attributes", out var at) ? at : default)
                    .FirstOrDefault(at => at.ValueKind == JsonValueKind.Object && (Text(at, "chord_chart").Length > 0 || Text(at, "lyrics").Length > 0));
                if (arrangement.ValueKind != JsonValueKind.Object)
                {
                    warnings.Add(CoreText.F("“{0}” has no lyrics in Planning Center and was skipped.", song.Title));
                    continue;
                }

                var chart = Text(arrangement, "chord_chart");
                var (lyrics, titles) = ConvertChart(chart.Length > 0 ? chart : Text(arrangement, "lyrics"));
                song.Lyrics = lyrics;
                song.Key = Text(arrangement, "chord_chart_key");
                song.Sequence = Sequence(arrangement, titles);
                songs.Add(new ImportedSong(song, id));
                progress?.Report(songs.Count);
            }
        }

        return new SongReadResult(songs, warnings);
    }

    /// <summary>A client for the Services API that signs in with a personal access token.</summary>
    internal static HttpClient CreateClient(Func<HttpMessageHandler>? handlerFactory, string applicationId, string secret)
    {
        var http = new HttpClient(handlerFactory?.Invoke() ?? new HttpClientHandler(), disposeHandler: true)
        {
            BaseAddress = new Uri(ApiBase),
            Timeout = TimeSpan.FromSeconds(60),
        };
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(applicationId.Trim() + ":" + secret.Trim()));
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Cantibeam");
        return http;
    }

    /// <summary>A song with its arrangement's chord chart or lyrics, key and sequence, as the song import makes it.</summary>
    internal static Song? SongFrom(JsonElement songAttributes, JsonElement arrangementAttributes)
    {
        var song = new Song
        {
            Title = Text(songAttributes, "title"),
            Author = Text(songAttributes, "author"),
            Copyright = Text(songAttributes, "copyright"),
            Ccli = Text(songAttributes, "ccli_number"),
        };
        if (arrangementAttributes.ValueKind != JsonValueKind.Object)
        {
            return song;
        }

        var chart = Text(arrangementAttributes, "chord_chart");
        var (lyrics, titles) = ConvertChart(chart.Length > 0 ? chart : Text(arrangementAttributes, "lyrics"));
        song.Lyrics = lyrics;
        song.Key = Text(arrangementAttributes, "chord_chart_key");
        song.Sequence = Sequence(arrangementAttributes, titles);
        return song;
    }

    /// <summary>
    /// Converts a Planning Center chord chart or lyrics to Cantibeam lyrics: section headers such as
    /// "VERSE 1" or "C2" become titles, [G] chords become chord lines, and page breaks and repeat marks go.
    /// Returns the lyrics and the section titles found.
    /// </summary>
    public static (string Lyrics, IReadOnlyList<string> Titles) ConvertChart(string chart)
    {
        var sections = new List<(string Title, List<string> Lines)>();
        (string Title, List<string> Lines)? current = null;
        foreach (var raw in (chart ?? string.Empty).ReplaceLineEndings("\n").Split('\n'))
        {
            var line = RepeatMark().Replace(raw, string.Empty).TrimEnd();
            var trimmed = line.Trim();
            if (trimmed.Equals("PAGE_BREAK", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("COLUMN_BREAK", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (Header(trimmed) is { } title)
            {
                current = (title, []);
                sections.Add(current.Value);
                continue;
            }

            if (trimmed.Length == 0)
            {
                // A blank line ends the section; text after it without a header is a section of its own.
                if (current is { Lines.Count: > 0 })
                {
                    current = null;
                }

                continue;
            }

            if (current is null)
            {
                current = (string.Empty, []);
                sections.Add(current.Value);
            }

            current.Value.Lines.Add(line);
        }

        var lyrics = ImportText.JoinSections(sections.Select(s => (s.Title, InlineChords.ToChordLines(s.Lines))));
        return (lyrics, [.. sections.Select(s => s.Title).Where(t => t.Length > 0)]);
    }

    /// <summary>The section title for a header line such as "VERSE 1", "Chorus:", "(Bridge)" or "PC"; null for other lines.</summary>
    private static string? Header(string line)
    {
        var text = line.Trim().Trim('(', ')', '[', ']').TrimEnd(':').Trim();
        if (text.Length is 0 or > 30)
        {
            return null;
        }

        if (ShortCode().Match(text) is { Success: true } code)
        {
            var letters = code.Groups[1].Value.ToUpperInvariant();
            var number = code.Groups[2].Value;
            var name = letters switch
            {
                "PC" => "Pre-Chorus",
                "I" => "Intro",
                "O" => "Outro",
                "M" => "Misc",
                _ => ImportText.SectionName(letters),
            };
            return number.Length == 0 ? name : $"{name} {number}";
        }

        if (!NamedHeader().IsMatch(text))
        {
            return null;
        }

        // "VERSE 1" reads better as "Verse 1".
        return text.Any(char.IsLower) ? text : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text.ToLowerInvariant());
    }

    internal static string Sequence(JsonElement arrangement, IReadOnlyList<string> titles)
    {
        if (!arrangement.TryGetProperty("sequence", out var sequence) || sequence.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var known = new HashSet<string>(titles.Select(LyricsParser.SequenceKey), StringComparer.OrdinalIgnoreCase);
        var keys = sequence.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.String)
            .Select(e => Header(e.GetString() ?? string.Empty))
            .OfType<string>()
            .Select(LyricsParser.SequenceKey)
            .ToList();
        return keys.Count > 0 && keys.All(known.Contains) ? string.Join(' ', keys) : string.Empty;
    }

    internal static Task<JsonDocument> GetJsonAsync(HttpClient http, string url, CancellationToken cancellationToken) =>
        SendJsonAsync(http, HttpMethod.Get, url, null, cancellationToken);

    /// <summary>Sends a request (with a JSON:API body, or none) and reads the JSON answer, waiting when Planning Center asks to.</summary>
    internal static async Task<JsonDocument> SendJsonAsync(HttpClient http, HttpMethod method, string url, string? json, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            HttpResponseMessage response;
            try
            {
                using var request = new HttpRequestMessage(method, url);
                if (json is not null)
                {
                    request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                }

                response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new IOException(CoreText.F("Planning Center could not be reached: {0}", ex.Message), ex);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IOException(CoreText.T("Planning Center did not answer in time."), ex);
            }

            using (response)
            {
                // Planning Center allows 100 requests per 20 seconds; it says how long to wait.
                if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 10)
                {
                    var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5);
                    await Task.Delay(wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    throw new UnauthorizedAccessException(method == HttpMethod.Get
                        ? CoreText.T("Planning Center did not accept the application ID and secret, or the account has no access to Services.")
                        : CoreText.T("Planning Center did not let this account change the plan. Ask for Editor rights on the service type."));
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new IOException(CoreText.F("Planning Center answered with an error ({0}).", (int)response.StatusCode));
                }

                var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    return await JsonDocument.ParseAsync(stream, default, cancellationToken).ConfigureAwait(false);
                }
                catch (JsonException ex)
                {
                    throw new InvalidDataException(CoreText.T("Planning Center sent an answer that could not be read."), ex);
                }
            }
        }
    }

    internal static JsonElement[] Data(JsonElement root) =>
        root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array ? [.. data.EnumerateArray()] : [];

    internal static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim() ?? string.Empty,
            JsonValueKind.Number => value.GetRawText(),
            _ => string.Empty,
        } : string.Empty;

    [GeneratedRegex(@"[(]\s*(?:\d+\s*[xX]|[xX]\s*\d+|REPEAT)\s*[)]", RegexOptions.IgnoreCase)]
    private static partial Regex RepeatMark();

    [GeneratedRegex(@"^(PC|[VCBTIOEM])\s*(\d*)$", RegexOptions.IgnoreCase)]
    private static partial Regex ShortCode();

    /// <summary>A section word, optionally followed by a number such as 2 or 2a; never a lyric line.</summary>
    [GeneratedRegex(@"^(verse|chorus|pre-?\s?chorus|bridge|tag|intro|outro|interlude|instrumental|ending|coda|refrain|vamp|misc)(\s*\d+[a-z]?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex NamedHeader();
}
