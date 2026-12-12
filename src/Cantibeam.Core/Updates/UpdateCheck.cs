using System.Text.Json;

namespace Cantibeam.Core.Updates;

/// <summary>A newer Cantibeam release: its version, its name and the GitHub page to download it from.</summary>
public sealed record UpdateInfo(Version Version, string Name, Uri ReleasePage);

/// <summary>
/// Asks GitHub for Cantibeam's latest release and tells whether it is newer than this one. Only the release
/// GitHub marks as latest counts, so drafts and pre-releases are never offered.
/// </summary>
public static class UpdateCheck
{
    /// <summary>The GitHub API address of the latest release, for a repository address such as https://github.com/owner/name.</summary>
    public static Uri? LatestReleaseApi(string repositoryUrl)
    {
        if (!Uri.TryCreate(repositoryUrl?.Trim().TrimEnd('/'), UriKind.Absolute, out var repository)
            || repository.Scheme != Uri.UriSchemeHttps
            || !string.Equals(repository.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var parts = repository.AbsolutePath.Trim('/').Split('/');
        if (parts.Length != 2 || parts.Any(string.IsNullOrWhiteSpace))
        {
            return null;
        }

        var name = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
        return new Uri($"https://api.github.com/repos/{Uri.EscapeDataString(parts[0])}/{Uri.EscapeDataString(name)}/releases/latest");
    }

    /// <summary>The version in a release tag such as V2027.1 or v2027.1.2; null when the tag holds none.</summary>
    public static Version? ParseVersion(string? tag)
    {
        var text = tag?.Trim() ?? string.Empty;
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        return text.Contains('.', StringComparison.Ordinal) && Version.TryParse(text, out var version) ? Normalise(version) : null;
    }

    /// <summary>
    /// The release described by GitHub's answer (the JSON of releases/latest) when it is newer than
    /// <paramref name="current"/>; null when it is not, or the answer cannot be used.
    /// </summary>
    public static UpdateInfo? Newer(string json, Version current)
    {
        ArgumentNullException.ThrowIfNull(current);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || IsTrue(root, "draft") || IsTrue(root, "prerelease"))
            {
                return null;
            }

            var tag = Text(root, "tag_name");
            if (ParseVersion(tag) is not { } version || version <= Normalise(current))
            {
                return null;
            }

            // Only a page on github.com is opened: the answer decides which address the browser gets.
            if (!Uri.TryCreate(Text(root, "html_url"), UriKind.Absolute, out var page)
                || page.Scheme != Uri.UriSchemeHttps
                || !string.Equals(page.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var name = Text(root, "name");
            return new UpdateInfo(version, string.IsNullOrWhiteSpace(name) ? tag! : name.Trim(), page);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Asks GitHub for the latest release of <paramref name="repositoryUrl"/>; null when there is no newer one.</summary>
    /// <exception cref="HttpRequestException">GitHub could not be reached or refused the request.</exception>
    public static async Task<UpdateInfo?> FindAsync(HttpClient http, string repositoryUrl, Version current, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (LatestReleaseApi(repositoryUrl) is not { } address)
        {
            return null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            // 404: no release published yet; anything else (rate limit, outage) is no reason to bother the user.
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return Newer(json, current);
    }

    /// <summary>The version as text without trailing zeros: 2027.1 rather than 2027.1.0.0.</summary>
    public static string Display(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return version.Revision > 0 ? version.ToString(4)
            : version.Build > 0 ? version.ToString(3)
            : version.ToString(2);
    }

    // 2027.1 and 2027.1.0.0 are the same version; Version itself orders the shorter one first.
    private static Version Normalise(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

    private static bool IsTrue(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
