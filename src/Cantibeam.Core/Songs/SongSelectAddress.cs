using System.Text.RegularExpressions;

namespace Cantibeam.Core.Songs;

/// <summary>Reads the CCLI song number from what the user copied on SongSelect.</summary>
public static partial class SongSelectAddress
{
    private const string Host = "songselect.ccli.com";

    /// <summary>
    /// The number in the address of a song's page, such as https://songselect.ccli.com/songs/22025/amazing-grace, or in
    /// the line "CCLI Song # 22025" on that page; null for anything else, so other copied text is left alone.
    /// </summary>
    public static string? Number(string? text)
    {
        var copied = (text ?? string.Empty).Trim();
        if (copied.Length is 0 or > 2000)
        {
            return null;
        }

        var match = Uri.TryCreate(copied, UriKind.Absolute, out var address) && address.Scheme is "https" or "http"
            ? address.Host.Equals(Host, StringComparison.OrdinalIgnoreCase) ? SongPath().Match(address.AbsolutePath) : Match.Empty
            : SongLine().Match(copied);
        return match.Success ? SongDetails.Clean(SongDetail.Ccli, match.Groups[1].Value) : null;
    }

    [GeneratedRegex(@"^(?:/[a-z]{2}(?:-[a-z]{2})?)?/songs/([0-9]{3,8})(?:/|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SongPath();

    [GeneratedRegex(@"^CCLI Song\s*(?:#|No\.?|Number:?)?\s*([0-9]{3,8})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SongLine();
}
