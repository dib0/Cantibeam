using System.Net;
using System.Text;
using System.Text.Json;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Cantibeam.Import.Songs;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Tests;

public sealed class PlanningCenterPlanTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-plans-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Upcoming_plans_of_every_service_type_come_soonest_first()
    {
        var server = new FakePlans();
        var plans = await new PlanningCenterPlans(() => server).GetUpcomingAsync("app", "secret", Ct);
        Assert.Equal(["Evening – 14 December 2026", "Sunday morning – 15 December 2026 – Advent 3", "Sunday morning – 22 December 2026"], plans.Select(p => p.ToString()));
        Assert.Equal(("10", "100"), (plans[1].ServiceTypeId, plans[1].PlanId));
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("app:secret")), server.Authorization);
        Assert.Contains(server.Requests, r => r.Contains("filter=future", StringComparison.Ordinal));

        await Assert.ThrowsAsync<InvalidDataException>(() => new PlanningCenterPlans(() => server).GetUpcomingAsync(" ", "secret", Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new PlanningCenterPlans(() => new FakePlans { Reject = true }).GetUpcomingAsync("app", "wrong", Ct));
    }

    [Fact]
    public async Task A_plan_becomes_a_schedule_with_library_songs_first()
    {
        var server = new FakePlans();
        var client = new PlanningCenterPlans(() => server);
        var plan = new PlanSummary("10", "100", "Sunday morning", "Advent 3", "15 December 2026", null);
        var entries = await client.GetItemsAsync("app", "secret", plan, Ct);
        Assert.Equal(
            [PlanEntryKind.Header, PlanEntryKind.Item, PlanEntryKind.Song, PlanEntryKind.Song, PlanEntryKind.Song, PlanEntryKind.Song, PlanEntryKind.Item, PlanEntryKind.Item],
            entries.Select(e => e.Kind));
        Assert.Equal("Welcome", entries[1].Title); // in the plan's order, not the server's
        var visitor = entries.Single(e => e.Title == "Visiting Song").Song!;
        Assert.Contains("Visit us", visitor.Lyrics, StringComparison.Ordinal);
        Assert.Equal("A", visitor.Key);

        using var songs = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await songs.InitialiseAsync(Ct);
        await songs.SaveAsync(new Song { Title = "Grace (our words)", Ccli = "22025", Lyrics = "Verse 1\nOur own grace" }, Ct);
        await songs.SaveAsync(new Song { Title = "be thou my vision", Lyrics = "Verse 1\nOur vision" }, Ct);
        Assert.Null(await songs.FindAsync(null, null, Ct));

        var result = await PlanSchedule.BuildAsync(entries, songs, Ct);
        var items = result.Schedule.Items;
        Assert.Equal(["Welcome", "Grace (our words)", "be thou my vision", "Visiting Song", "Unknown Song", "Sermon", "Blessing"], items.Select(i => i.Title));
        Assert.Equal("Our own grace", ((SongItem)items[1]).BuildSlides(new SlideOptions())[0].Lines[0]); // matched by CCLI number
        Assert.True(((SongItem)items[1]).Song.Id > 0);
        Assert.Equal(0, ((SongItem)items[3]).Song.Id); // not added to the library
        Assert.Equal("Unknown Song", Assert.IsType<TextItem>(items[4]).Text);
        Assert.Equal("Romans 8", Assert.IsType<TextItem>(items[5]).Text); // the description
        Assert.Equal(2, result.Report.Count);
        Assert.Equal(2, await songs.CountAsync(Ct));

        var empty = await PlanSchedule.BuildAsync([new PlanEntry(PlanEntryKind.Header, "Worship", "", null), new PlanEntry(PlanEntryKind.Item, "", "", null)], songs, Ct);
        Assert.Empty(empty.Schedule.Items);
        Assert.Equal("The plan has no items to show.", Assert.Single(empty.Report));
        await Assert.ThrowsAsync<ArgumentNullException>(() => PlanSchedule.BuildAsync(null!, songs, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.GetItemsAsync("app", "secret", null!, Ct));
    }

    /// <summary>A Planning Center Services API with two service types, three plans and one plan's items.</summary>
    [Fact]
    public async Task Sending_a_schedule_adds_only_what_the_plan_does_not_have()
    {
        var server = new FakePlans();
        var plan = new PlanSummary("10", "100", "Sunday morning", "Advent 3", "15 December 2026", null);
        var result = await new PlanningCenterPlans(() => server).SendAsync("app", "secret", plan,
        [
            new PlanItemToSend("welcome", "Good morning"),
            new PlanItemToSend("Children's corner", "  Story time\nfor the children  "),
            new PlanItemToSend(" ", "nothing"),
            new PlanItemToSend("Notices", new string('x', 400)),
            new PlanItemToSend("children's corner", "twice"),
        ], Ct);
        Assert.Equal(["Children's corner", "Notices"], result.Added);
        Assert.Equal(["welcome", "children's corner"], result.AlreadyThere);
        var first = server.Posted[0].GetProperty("data");
        Assert.Equal("Item", first.GetProperty("type").GetString());
        var attributes = first.GetProperty("attributes");
        Assert.Equal(("Children's corner", "item", 8), (attributes.GetProperty("title").GetString(), attributes.GetProperty("item_type").GetString(), attributes.GetProperty("sequence").GetInt32()));
        Assert.Equal("Story time\nfor the children", attributes.GetProperty("description").GetString());
        var notices = server.Posted[1].GetProperty("data").GetProperty("attributes");
        Assert.Equal(9, notices.GetProperty("sequence").GetInt32());
        Assert.Equal(250, notices.GetProperty("description").GetString()!.Length);
        Assert.Contains("POST /services/v2/service_types/10/plans/100/items", server.Requests);

        var readOnly = new FakePlans { RejectWrites = true };
        var denied = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new PlanningCenterPlans(() => readOnly).SendAsync("app", "secret", plan, [new PlanItemToSend("New", "")], Ct));
        Assert.Contains("Editor", denied.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidDataException>(() => new PlanningCenterPlans(() => server).SendAsync("app", "", plan, [], Ct));
    }

    internal sealed class FakePlans : HttpMessageHandler
    {
        public bool Reject { get; init; }

        public string? Authorization { get; private set; }

        public bool RejectWrites { get; init; }

        public List<string> Requests { get; } = [];

        /// <summary>The bodies of the items added to a plan.</summary>
        public List<JsonElement> Posted { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorization = request.Headers.Authorization?.ToString();
            var path = request.RequestUri!.PathAndQuery;
            lock (Requests)
            {
                Requests.Add(request.Method + " " + path);
            }

            if (Reject || (RejectWrites && request.Method != HttpMethod.Get))
            {
                return new HttpResponseMessage(RejectWrites ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized);
            }

            if (request.Method == HttpMethod.Post)
            {
                Posted.Add(JsonElement.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)));
                return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("""{"data":{"id":"99","type":"Item"}}""", Encoding.UTF8, "application/json") };
            }

            object body = path switch
            {
                _ when path.StartsWith("/services/v2/service_types?", StringComparison.Ordinal) => new
                {
                    data = new object[]
                    {
                        new { id = "10", type = "ServiceType", attributes = new { name = "Sunday morning" } },
                        new { id = "20", type = "ServiceType", attributes = new { name = "Evening" } },
                        new { type = "ServiceType" },
                    },
                },
                _ when path.StartsWith("/services/v2/service_types/10/plans?", StringComparison.Ordinal) => new
                {
                    data = new object[]
                    {
                        Plan("101", "", "22 December 2026", "2026-12-22T10:00:00Z"),
                        Plan("100", "Advent 3", "15 December 2026", "2026-12-15T10:00:00Z"),
                        new { id = "102" },
                    },
                },
                _ when path.StartsWith("/services/v2/service_types/20/plans?", StringComparison.Ordinal) => new { data = new object[] { Plan("200", "", "14 December 2026", "2026-12-14T18:00:00Z") } },
                _ when path.StartsWith("/services/v2/service_types/10/plans/100/items?", StringComparison.Ordinal) => new
                {
                    data = new object[]
                    {
                        Item("7", 7, "Blessing", "item", ""),
                        Item("1", 1, "Worship", "header", ""),
                        Item("2", 2, "Welcome", "item", "Good morning everyone"),
                        SongItem("3", 3, "Amazing Grace", "s1", "a1"),
                        SongItem("4", 4, "Be Thou My Vision", "s2", null),
                        SongItem("5", 5, "Visiting Song", "s3", "a3"),
                        SongItem("6", 6, "Unknown Song", null, null),
                        Item("8", 6, "Sermon", "item", "Romans 8"),
                        new { id = "9" },
                    },
                    included = new object[]
                    {
                        new { id = "s1", type = "Song", attributes = new { title = "Amazing Grace", ccli_number = 22025, author = "John Newton" } },
                        new { id = "a1", type = "Arrangement", attributes = new { chord_chart = "Verse 1\nAmazing grace", chord_chart_key = "G" } },
                        new { id = "s2", type = "Song", attributes = new { title = "Be Thou My Vision" } },
                        new { id = "s3", type = "Song", attributes = new { title = "", author = "Guest" } },
                        new { id = "a3", type = "Arrangement", attributes = new { lyrics = "Verse 1\nVisit us", chord_chart_key = "A", sequence = new[] { "Verse 1" } } },
                    },
                },
                _ => new { data = Array.Empty<object>() },
            };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
        }

        private static object Plan(string id, string title, string dates, string sort) =>
            new { id, type = "Plan", attributes = new { title, dates, sort_date = sort } };

        private static object Item(string id, int sequence, string title, string kind, string description) =>
            new { id, type = "Item", attributes = new { title, item_type = kind, description, sequence } };

        private static object SongItem(string id, int sequence, string title, string? song, string? arrangement) => new
        {
            id,
            type = "Item",
            attributes = new { title, item_type = "song", description = "", sequence },
            relationships = new
            {
                song = new { data = song is null ? null : new { type = "Song", id = song } },
                arrangement = new { data = arrangement is null ? null : new { type = "Arrangement", id = arrangement } },
            },
        };
    }
}
