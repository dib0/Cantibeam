namespace Cantibeam.Core.Schedules;

/// <summary>
/// A web address in the schedule: a live stream or video file that VLC plays (HLS, RTSP, RTMP, SRT), or a web page
/// or YouTube video that a browser on the projector shows.
/// </summary>
public sealed class WebItem(string title, string address) : ScheduleItem, INamedItem
{
    private static readonly string[] StreamSchemes = ["rtsp", "rtsps", "rtmp", "rtmps", "srt", "udp", "rtp", "mms"];
    private static readonly string[] StreamExtensions = [".m3u8", ".mpd", ".ts", ".mp4", ".webm", ".mkv", ".mov", ".mp3", ".aac", ".ogg", ".m4a"];

    public string Name { get; set; } = title;

    public string Address { get; set; } = address;

    public override ScheduleItemKind Kind => ScheduleItemKind.Web;

    public override string Title => Name;

    /// <summary>Whether VLC plays it; otherwise it is a page for the browser.</summary>
    public bool IsStreamed => IsStream(Address);

    public override bool CanEnd => IsStreamed;

    /// <summary>An address as typed, made complete ("church.org" is https://church.org); null when it is no address Cantibeam opens.</summary>
    public static string? Clean(string? address)
    {
        var text = (address ?? string.Empty).Trim();
        if (text.Length is 0 or > 2000)
        {
            return null;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Host.Length > 0
            && (uri.Scheme is "http" or "https" || StreamSchemes.Contains(uri.Scheme))
            ? text
            : null;
    }

    /// <summary>Whether an address is a stream or media file for VLC, from its scheme or extension.</summary>
    public static bool IsStream(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && (StreamSchemes.Contains(uri.Scheme)
            || uri.Scheme is "http" or "https" && StreamExtensions.Contains(Path.GetExtension(uri.AbsolutePath), StringComparer.OrdinalIgnoreCase));

    /// <summary>The video of a YouTube address (watch, share, live, shorts or embed), or null for any other.</summary>
    public static string? YouTubeId(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return null;
        }

        var host = uri.Host.StartsWith("www.", StringComparison.Ordinal) || uri.Host.StartsWith("m.", StringComparison.Ordinal)
            ? uri.Host[(uri.Host.IndexOf('.', StringComparison.Ordinal) + 1)..]
            : uri.Host;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var id = host switch
        {
            "youtu.be" when parts.Length > 0 => parts[0],
            "youtube.com" or "youtube-nocookie.com" when parts is ["live" or "shorts" or "embed", var video, ..] => video,
            "youtube.com" when parts is ["watch"] => uri.Query.TrimStart('?').Split('&').FirstOrDefault(q => q.StartsWith("v=", StringComparison.Ordinal))?[2..],
            _ => null,
        };
        return id is { Length: >= 6 and <= 20 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? id : null;
    }

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        [IsStreamed ? new Slide { Label = Title, VideoPath = Address } : new Slide { Label = Title, WebAddress = Address }];
}
