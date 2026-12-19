using System.Net;
using System.Net.Http;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;

namespace Cantibeam.Tests;

public sealed class OnlineBibleTests
{
    /// <summary>API.Bible with one small Bible in Dutch.</summary>
    private sealed class Service : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string? Key { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.AbsolutePath);
            Key = request.Headers.GetValues("api-key").Single();
            var json = request.RequestUri.AbsolutePath switch
            {
                "/v1/bibles" => """{"data":[{"id":"b1","name":"Dutch","nameLocal":"Nederlands","language":{"name":"Dutch"},"copyright":"© 2020\n Bond"},{"id":""}]}""",
                var p when p.EndsWith("/books", StringComparison.Ordinal) => """{"data":[{"id":"JHN","name":"Johannes","abbreviation":"Joh","chapters":[{"number":"intro"},{"number":"1"},{"number":"2"},{"number":"3"},{"number":"4"},{"number":"5"},{"number":"6"}]},{"id":"TOB","name":"Tobit","chapters":[{"number":"1"}]}]}""",
                var p when p.EndsWith("/passages/JHN.3", StringComparison.Ordinal) => """
                    {"data":{"copyright":"© Bond","content":[
                      {"name":"para","type":"tag","items":[
                        {"name":"verse","type":"tag","attrs":{"number":"16"},"items":[{"text":"16","type":"text"}]},
                        {"text":"Want zo lief ","type":"text","attrs":{"verseId":"JHN.3.16"}},
                        {"name":"char","type":"tag","items":[{"text":"had God","type":"text","attrs":{"verseId":"JHN.3.16"}}]}]},
                      {"name":"para","type":"tag","items":[
                        {"text":"de wereld.","type":"text","attrs":{"verseId":"JHN.3.16"}},
                        {"text":"Want God ","type":"text","attrs":{"verseId":"JHN.3.17"}}]}]}}
                    """,
                _ => """{"data":{"content":[]}}""",
            };
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(json) });
        }
    }

    private static BibleReference Ref(string text) => BibleReferenceParser.TryParse(text, out var reference) ? reference : throw new ArgumentException(text);

    [Fact]
    public async Task The_bibles_of_a_key_are_listed()
    {
        var service = new Service();
        using var client = new ApiBibleClient("secret", service);
        Assert.Equal(new OnlineBibleInfo("b1", "Nederlands", "Dutch", "© 2020 Bond"), Assert.Single(await client.ListAsync(TestContext.Current.CancellationToken)));
        Assert.Equal("secret", service.Key);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "does not accept the key")]
    [InlineData(HttpStatusCode.TooManyRequests, "reached its limit")]
    [InlineData(HttpStatusCode.InternalServerError, "error 500")]
    public async Task An_error_is_told_in_words(HttpStatusCode status, string expected)
    {
        using var client = new ApiBibleClient("secret", new Service { Status = status });
        var error = await Assert.ThrowsAsync<OnlineBibleException>(() => client.ListAsync(TestContext.Current.CancellationToken));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_passage_is_fetched_once_with_its_copyright_and_expires_after_30_days()
    {
        var service = new Service();
        using var client = new ApiBibleClient("secret", service);
        var bible = OnlineBibleText.Create(new OnlineBibleInfo("b1", "Nederlands"), client);
        var online = bible.Online!;
        var reference = Ref("jhn 3:16-17");
        Assert.True(online.Needs(null));
        Assert.True(online.Needs(reference));
        await online.LoadAsync(reference, TestContext.Current.CancellationToken);
        Assert.False(online.Needs(reference));
        await online.LoadAsync(reference, TestContext.Current.CancellationToken);
        Assert.Equal(2, service.Asked.Count); // The books and one chapter.
        Assert.Equal([43, 67], bible.Books.Select(b => b.Number));
        Assert.Equal([1, 2, 3, 4, 5, 6], bible.Books[0].Chapters.Select(c => c.Number));

        var item = BiblePassageItem.Create(bible, reference)!;
        Assert.Equal(["Want zo lief had God de wereld.", "Want God"], item.Verses.Select(v => v.Text));
        Assert.Equal("© Bond", item.Copyright);
        Assert.Equal(["Johannes 3:16-17 (Nederlands)", "© Bond"], item.BuildSlides(new SlideOptions())[0].FooterLines);
        var today = item.FetchedOn!.Value;
        Assert.False(item.IsExpired(today.AddDays(29)));
        Assert.True(item.IsExpired(today.AddDays(30)));

        var loaded = Assert.IsType<BiblePassageItem>(ScheduleItemTypes.Load(ScheduleItemTypes.Save(item, f => f), f => f));
        Assert.Equal((item.Copyright, item.FetchedOn), (loaded.Copyright, loaded.FetchedOn));

        var many = await Assert.ThrowsAsync<OnlineBibleException>(() => OnlineBibleText.Create(new OnlineBibleInfo("b1", "Again"), client).Online!.LoadAsync(Ref("Johannes 1-6"), TestContext.Current.CancellationToken));
        Assert.Contains("5", many.Message, StringComparison.Ordinal);
    }

    private static Bible File(string name, string text) =>
        new(name, name + ".xml", [new BibleBook(43, "John", "Jn", [new BibleChapter(3, [new BibleVerse(16, text), new BibleVerse(17, text + " 17")])])]);

    [Fact]
    public void Up_to_four_bibles_are_shown_together_and_stored()
    {
        Bible[] bibles = [File("A", "a"), File("B", "b"), File("C", "c"), File("D", "d"), File("E", "e")];
        var item = BiblePassageItem.Create(bibles[0], Ref("John 3:16"), bibles[1], null, bibles[0], bibles[2], bibles[3], bibles[4])!;
        Assert.Equal(["A", "B", "C", "D"], item.AllBibles);
        Assert.Equal("John 3:16 (A / B / C / D)", item.Title);
        Assert.Null(item.FetchedOn);
        var slide = Assert.Single(item.BuildSlides(new SlideOptions()));
        Assert.True(slide.SideBySide);
        Assert.Equal(["16 b"], slide.TranslationLines);
        Assert.Equal(["16 c", "16 d"], slide.MoreColumns);
        Assert.Equal(item.Title, item.Copy().Title);

        var loaded = Assert.IsType<BiblePassageItem>(ScheduleItemTypes.Load(ScheduleItemTypes.Save(item, f => f), f => f));
        Assert.Equal(item.AllBibles, loaded.AllBibles);
        Assert.Equal(slide.MoreColumns, loaded.BuildSlides(new SlideOptions())[0].MoreColumns);
    }
}
