using Cantibeam.Core.Updates;

namespace Cantibeam.Tests;

public class UpdateCheckTests
{
    private static string Release(string tag, bool draft = false, bool prerelease = false, string url = "https://github.com/dib0/Cantibeam/releases/tag/{0}") =>
        $$"""{"tag_name":"{{tag}}","name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(prerelease ? "true" : "false")}},"html_url":"{{url.Replace("{0}", tag, StringComparison.Ordinal)}}"}""";

    [Fact]
    public void The_api_address_comes_from_the_repository_address()
    {
        Assert.Equal(new Uri("https://api.github.com/repos/dib0/Cantibeam/releases/latest"), UpdateCheck.LatestReleaseApi("https://github.com/dib0/Cantibeam"));
        Assert.Equal(new Uri("https://api.github.com/repos/dib0/Cantibeam/releases/latest"), UpdateCheck.LatestReleaseApi("https://github.com/dib0/Cantibeam.git/"));
        Assert.Null(UpdateCheck.LatestReleaseApi("https://example.com/dib0/Cantibeam"));
        Assert.Null(UpdateCheck.LatestReleaseApi("http://github.com/dib0/Cantibeam"));
        Assert.Null(UpdateCheck.LatestReleaseApi(string.Empty));
    }

    [Theory]
    [InlineData("V2027.1", "2027.1.0.0")]
    [InlineData("v2027.1.2", "2027.1.2.0")]
    [InlineData("2026.3", "2026.3.0.0")]
    public void Release_tags_give_versions(string tag, string expected) =>
        Assert.Equal(Version.Parse(expected), UpdateCheck.ParseVersion(tag));

    [Theory]
    [InlineData("latest")]
    [InlineData("V2027")]
    [InlineData("")]
    [InlineData(null)]
    public void Tags_without_a_version_give_none(string? tag) => Assert.Null(UpdateCheck.ParseVersion(tag));

    [Fact]
    public void A_newer_release_is_offered_with_its_page()
    {
        var update = UpdateCheck.Newer(Release("V2027.2"), new Version(2027, 1, 0, 0));

        Assert.NotNull(update);
        Assert.Equal(new Version(2027, 2, 0, 0), update.Version);
        Assert.Equal(new Uri("https://github.com/dib0/Cantibeam/releases/tag/V2027.2"), update.ReleasePage);
    }

    [Theory]
    [InlineData("V2027.1")]
    [InlineData("V2026.3")]
    public void The_same_or_an_older_release_is_not_offered(string tag) =>
        Assert.Null(UpdateCheck.Newer(Release(tag), new Version(2027, 1, 0, 0)));

    [Fact]
    public void Drafts_pre_releases_and_pages_elsewhere_are_not_offered()
    {
        var current = new Version(2027, 1);
        Assert.Null(UpdateCheck.Newer(Release("V2028.0", draft: true), current));
        Assert.Null(UpdateCheck.Newer(Release("V2028.0", prerelease: true), current));
        Assert.Null(UpdateCheck.Newer(Release("V2028.0", url: "https://evil.example/{0}"), current));
        Assert.Null(UpdateCheck.Newer("not json", current));
    }

    [Fact]
    public void Versions_are_shown_without_trailing_zeros()
    {
        Assert.Equal("2027.1", UpdateCheck.Display(new Version(2027, 1, 0, 0)));
        Assert.Equal("2027.1.2", UpdateCheck.Display(new Version(2027, 1, 2, 0)));
    }
}
