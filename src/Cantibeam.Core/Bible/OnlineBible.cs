using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Cantibeam.Core.Bible;

/// <summary>A Bible of API.Bible that was chosen in Options.</summary>
public sealed record OnlineBibleInfo(string Id, string Name, string Language = "", string Copyright = "");

/// <summary>Something the online Bible service could not do, in words for the user.</summary>
public sealed class OnlineBibleException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Reads Bibles from API.Bible (American Bible Society) with the church's own key. Nothing is written to disk
/// here: their rules let an application keep text for at most 30 days, see <see cref="Schedules.BiblePassageItem.IsExpired"/>.
/// </summary>
public sealed class ApiBibleClient : IDisposable
{
    /// <summary>For how long fetched text may be used before it has to be fetched again.</summary>
    public const int KeepDays = 30;

    private readonly HttpClient _http;

    public ApiBibleClient(string key, HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri("https://rest.api.bible/v1/"),
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 20_000_000,
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("api-key", key);
    }

    /// <summary>The Bibles this key may read.</summary>
    public async Task<IReadOnlyList<OnlineBibleInfo>> ListAsync(CancellationToken cancellationToken = default)
    {
        using var answer = await GetAsync("bibles?include-full-details=true", cancellationToken).ConfigureAwait(false);
        return [.. Items(answer.RootElement, "data")
            .Select(b => new OnlineBibleInfo(
                Text(b, "id"),
                Text(b, "nameLocal") is { Length: > 0 } local ? local : Text(b, "name"),
                b.TryGetProperty("language", out var language) ? Text(language, "name") : string.Empty,
                Plain(Text(b, "copyright"))))
            .Where(b => b.Id.Length > 0 && b.Name.Length > 0)
            .OrderBy(b => b.Language, StringComparer.CurrentCultureIgnoreCase).ThenBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The books of a Bible: their code ("GEN"), name, short name and number of each chapter.</summary>
    internal async Task<IReadOnlyList<(string Id, string Name, string ShortName, IReadOnlyList<int> Chapters)>> BooksAsync(string bible, CancellationToken cancellationToken)
    {
        using var answer = await GetAsync($"bibles/{Uri.EscapeDataString(bible)}/books?include-chapters=true", cancellationToken).ConfigureAwait(false);
        return [.. Items(answer.RootElement, "data").Select(b => (
            Text(b, "id"), Text(b, "name"), Text(b, "abbreviation"),
            // "intro" is no chapter to show.
            (IReadOnlyList<int>)[.. Items(b, "chapters").Select(c => int.TryParse(Text(c, "number"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).Where(n => n > 0)]))];
    }

    /// <summary>The verses of a chapter, and the copyright line that belongs with them.</summary>
    internal async Task<(IReadOnlyList<BibleVerse> Verses, string Copyright)> ChapterAsync(string bible, string book, int chapter, CancellationToken cancellationToken)
    {
        using var answer = await GetAsync(
            $"bibles/{Uri.EscapeDataString(bible)}/passages/{Uri.EscapeDataString($"{book}.{chapter.ToString(CultureInfo.InvariantCulture)}")}?content-type=json&include-notes=false&include-titles=false&include-chapter-numbers=false",
            cancellationToken).ConfigureAwait(false);
        if (!answer.RootElement.TryGetProperty("data", out var data))
        {
            return ([], string.Empty);
        }

        var verses = new SortedDictionary<int, StringBuilder>();
        foreach (var block in Items(data, "content"))
        {
            Read(block, verses, 0);

            // A new paragraph or line of poetry: its words do not run on from the last ones.
            foreach (var text in verses.Values)
            {
                text.Append(' ');
            }
        }

        return ([.. verses.Select(v => new BibleVerse(v.Key, Plain(v.Value.ToString()))).Where(v => v.Text.Length > 0)], Plain(Text(data, "copyright")));
    }

    // Words of a verse carry its id ("GEN.1.1"); verse numbers and titles do not.
    private static void Read(JsonElement node, SortedDictionary<int, StringBuilder> verses, int depth)
    {
        if (node.ValueKind != JsonValueKind.Object || depth > 30)
        {
            return;
        }

        if (Text(node, "type") == "text" && node.TryGetProperty("attrs", out var attrs)
            && Text(attrs, "verseId").Split('-')[0].Split('.') is [_, _, var number]
            && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var verse))
        {
            if (!verses.TryGetValue(verse, out var text))
            {
                verses[verse] = text = new StringBuilder();
            }

            text.Append(Text(node, "text"));
        }

        foreach (var child in Items(node, "items"))
        {
            Read(child, verses, depth + 1);
        }
    }

    private async Task<JsonDocument> GetAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(path, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new OnlineBibleException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => CoreText.T("API.Bible does not accept the key, or the key may not read this Bible."),
                    HttpStatusCode.TooManyRequests => CoreText.T("The API.Bible key has reached its limit for now."),
                    _ => CoreText.F("API.Bible answered with error {0}.", (int)response.StatusCode),
                });
            }

            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new OnlineBibleException(CoreText.T("API.Bible could not be reached. Check the internet connection."), ex);
        }
    }

    private static string Text(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim('\n', '\r') : string.Empty;

    private static JsonElement[] Items(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray()] : [];

    private static string Plain(string text) => string.Join(' ', text.Replace('¶', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// The text behind a <see cref="Bible"/> that comes from API.Bible: its books and chapters are there after the
/// first use, and a chapter's verses once something asked for them. Used from one thread (the interface).
/// </summary>
public sealed class OnlineBibleText
{
    /// <summary>The most chapters fetched for one reference: every chapter is a request of the key's monthly number.</summary>
    public const int MaxChapters = 5;

    // API.Bible's codes of the 66 books, in Cantibeam's order.
    private static readonly string[] Codes =
    [
        "GEN", "EXO", "LEV", "NUM", "DEU", "JOS", "JDG", "RUT", "1SA", "2SA", "1KI", "2KI", "1CH", "2CH", "EZR", "NEH", "EST", "JOB", "PSA", "PRO", "ECC", "SNG",
        "ISA", "JER", "LAM", "EZK", "DAN", "HOS", "JOL", "AMO", "OBA", "JON", "MIC", "NAM", "HAB", "ZEP", "HAG", "ZEC", "MAL",
        "MAT", "MRK", "LUK", "JHN", "ACT", "ROM", "1CO", "2CO", "GAL", "EPH", "PHP", "COL", "1TH", "2TH", "1TI", "2TI", "TIT", "PHM", "HEB", "JAS", "1PE", "2PE", "1JN", "2JN", "3JN", "JUD", "REV",
    ];

    private readonly OnlineBibleInfo _info;
    private readonly ApiBibleClient _client;
    private readonly List<BibleBook> _books = [];
    private readonly Dictionary<BibleBook, string> _codes = [];
    private readonly Dictionary<BibleChapter, List<BibleVerse>> _waiting = [];

    private OnlineBibleText(OnlineBibleInfo info, ApiBibleClient client)
    {
        _info = info;
        _client = client;
        Bible = new Bible(info.Name, string.Empty, _books) { Online = this, Copyright = info.Copyright };
    }

    public Bible Bible { get; }

    /// <summary>The Bible as the rest of Cantibeam uses it.</summary>
    public static Bible Create(OnlineBibleInfo info, ApiBibleClient client) => new OnlineBibleText(info, client).Bible;

    /// <summary>Whether something has to be fetched before <paramref name="reference"/> can be shown; null asks for the books only.</summary>
    public bool Needs(BibleReference? reference) => _books.Count == 0 || Missing(reference).Any();

    private IEnumerable<(BibleBook Book, BibleChapter Chapter)> Missing(BibleReference? reference)
    {
        if (reference is null || BibleReferenceParser.FindBook(Bible, reference.BookText) is not { } book)
        {
            return [];
        }

        return book.Chapters.Where(c => c.Number >= reference.Chapter && c.Number <= (reference.ToChapter ?? reference.Chapter) && _waiting.ContainsKey(c)).Select(c => (book, c));
    }

    /// <summary>Fetches what <see cref="Needs"/> says is missing.</summary>
    /// <exception cref="OnlineBibleException">It could not be fetched.</exception>
    public async Task LoadAsync(BibleReference? reference, CancellationToken cancellationToken = default)
    {
        if (_books.Count == 0)
        {
            var books = await _client.BooksAsync(_info.Id, cancellationToken);
            if (_books.Count == 0)
            {
                AddBooks(books);
            }
        }

        var missing = Missing(reference).ToArray();
        if (missing.Length > MaxChapters)
        {
            throw new OnlineBibleException(CoreText.F("From an online Bible at most {0} chapters are fetched at a time.", MaxChapters));
        }

        foreach (var (book, chapter) in missing)
        {
            var (verses, copyright) = await _client.ChapterAsync(_info.Id, _codes[book], chapter.Number, cancellationToken);
            if (_waiting.Remove(chapter, out var list))
            {
                list.AddRange(verses);
            }

            if (copyright.Length > 0)
            {
                Bible.Copyright = copyright;
            }
        }
    }

    private void AddBooks(IReadOnlyList<(string Id, string Name, string ShortName, IReadOnlyList<int> Chapters)> books)
    {
        var extra = Codes.Length;
        foreach (var (id, name, shortName, numbers) in books)
        {
            if (id.Length == 0 || numbers.Count == 0)
            {
                continue;
            }

            var chapters = new List<BibleChapter>();
            foreach (var number in numbers)
            {
                var verses = new List<BibleVerse>();
                var chapter = new BibleChapter(number, verses);
                _waiting[chapter] = verses;
                chapters.Add(chapter);
            }

            var at = Array.IndexOf(Codes, id.ToUpperInvariant());
            var book = new BibleBook(at >= 0 ? at + 1 : ++extra, name.Length > 0 ? name : id, shortName.Length > 0 ? shortName : id, chapters);
            _codes[book] = id;
            _books.Add(book);
        }
    }
}
