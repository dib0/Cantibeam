using System.Net;
using System.Text;

namespace Cantibeam.App.Tests;

/// <summary>GitHub's releases API for the update check: the latest release, or 404 when none is set.</summary>
internal sealed class FakeGitHub : HttpMessageHandler
{
    /// <summary>The tag of the latest release; null answers 404, as for a repository without releases.</summary>
    public string? LatestTag { get; set; }

    /// <summary>When set, the request fails as without a network.</summary>
    public bool Offline { get; set; }

    public List<Uri> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!);
        if (Offline)
        {
            throw new HttpRequestException("No network.");
        }

        if (LatestTag is null)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        var json = $$"""{"tag_name":"{{LatestTag}}","name":"{{LatestTag}}","draft":false,"prerelease":false,"html_url":"https://github.com/dib0/Cantibeam/releases/tag/{{LatestTag}}"}""";
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }
}
