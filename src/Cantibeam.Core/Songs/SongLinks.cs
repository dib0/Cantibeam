namespace Cantibeam.Core.Songs;

/// <summary>A link to listen to a song or practise it: where it goes and the name of the site.</summary>
public sealed record SongLink(Uri Address, string Name);

/// <summary>
/// The links of a song (<see cref="Song.Links"/>): one web address per line, to a recording on YouTube, Spotify,
/// Apple Music or anywhere else. Only http and https addresses count, so a link is safe to open on a phone.
/// </summary>
public static class SongLinks
{
    /// <summary>The most text the links of one song take.</summary>
    public const int MaxLength = 1000;

    // The sites musicians use most, by the end of the host name.
    private static readonly (string Host, string Name)[] Sites =
    [
        ("youtube.com", "YouTube"), ("youtu.be", "YouTube"), ("spotify.com", "Spotify"), ("spotify.link", "Spotify"),
        ("music.apple.com", "Apple Music"), ("soundcloud.com", "SoundCloud"), ("vimeo.com", "Vimeo"), ("deezer.com", "Deezer"),
    ];

    /// <summary>The links in <paramref name="text"/>, in its order and each once; lines that are no web address are left out.</summary>
    public static IReadOnlyList<SongLink> Parse(string? text)
    {
        var links = new List<SongLink>();
        foreach (var line in Lines(text))
        {
            if (Address(line) is { } address && links.All(l => l.Address != address))
            {
                links.Add(new SongLink(address, NameOf(address)));
            }
        }

        return links;
    }

    /// <summary>The first line of <paramref name="text"/> that is no web address, or null when every line is one.</summary>
    public static string? FirstInvalid(string? text) => Lines(text).FirstOrDefault(line => Address(line) is null);

    /// <summary>The links as they are stored: one full address per line, without the lines that are none.</summary>
    public static string Clean(string? text)
    {
        var cleaned = string.Join('\n', Parse(text).Select(l => l.Address.AbsoluteUri));
        while (cleaned.Length > MaxLength)
        {
            // Whole links only: half an address leads nowhere.
            var cut = cleaned.LastIndexOf('\n');
            cleaned = cut < 0 ? string.Empty : cleaned[..cut];
        }

        return cleaned;
    }

    /// <summary>The web address a line stands for; "youtu.be/abc" gets https in front. Null when it is none.</summary>
    public static Uri? Address(string? line)
    {
        var text = line?.Trim() ?? string.Empty;
        if (text.Length == 0 || text.Any(char.IsWhiteSpace))
        {
            return null;
        }

        if (!text.Contains("://", StringComparison.Ordinal) && !text.Contains(':', StringComparison.Ordinal) && text.Contains('.', StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp)
               && address.Host.Contains('.', StringComparison.Ordinal) && address.UserInfo.Length == 0
            ? address
            : null;
    }

    private static string NameOf(Uri address)
    {
        var host = address.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? address.Host[4..] : address.Host;
        foreach (var (site, name) in Sites)
        {
            if (host.Equals(site, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + site, StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        return host;
    }

    private static string[] Lines(string? text) =>
        (text ?? string.Empty).Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
