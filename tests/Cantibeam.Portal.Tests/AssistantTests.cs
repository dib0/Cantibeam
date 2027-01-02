using System.Text;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Assistants;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.Services.Sync;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Tests;

/// <summary>AI assistants: the owner's switch, OAuth for registered clients, and what the planner may do.</summary>
public sealed class AssistantTests
{
    private const string Redirect = "https://claude.example/api/callback";
    private static readonly string Verifier = new('a', 60);

    private const string BibleXml =
        """<XMLBIBLE biblename="Test Bible"><BIBLEBOOK bnumber="43" bname="John"><CHAPTER cnumber="3"><VERS vnumber="16">For God so loved the world</VERS><VERS vnumber="17">For God sent not his Son</VERS></CHAPTER></BIBLEBOOK></XMLBIBLE>""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Registers a client and connects it for <paramref name="user"/>, as an AI system does.</summary>
    private static async Task<(RegisteredClient Client, TokenResponseDto Tokens)> ConnectAsync(PortalFixture portal, PortalUser user)
    {
        var client = await portal.Links.RegisterClientAsync("Claude", [Redirect], Ct);
        var code = await portal.Links.CreateCodeAsync(user.Id, "ignored", Redirect, Secrets.PkceChallenge(Verifier), client.ClientId, Ct);
        return (client, await portal.Links.ExchangeCodeAsync(code, Verifier, Redirect, client.ClientId, Ct));
    }

    private static AssistantPlanner Planner(PortalFixture portal) => portal.Get<AssistantPlanner>();

    [Theory]
    [InlineData("https://claude.ai/api/mcp/auth_callback", true)]
    [InlineData("http://127.0.0.1:33418/callback", true)]
    [InlineData("http://localhost:6274/oauth/callback", true)]
    [InlineData("http://[::1]:80/cb", true)]
    [InlineData("http://claude.example/callback", false)]
    [InlineData("https://claude.example/callback#x", false)]
    [InlineData("https://user@claude.example/callback", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("not a url", false)]
    [InlineData(null, false)]
    public void Assistants_may_register_https_or_local_redirects(string? uri, bool allowed) =>
        Assert.Equal(allowed, AppLinkService.IsAllowedAssistantRedirect(uri));

    [Fact]
    public async Task Clients_register_with_checked_redirects_and_a_clean_name()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var client = await portal.Links.RegisterClientAsync("  Claude\u0007 ", [Redirect, Redirect, "http://127.0.0.1:5000/cb"], Ct);
        Assert.StartsWith("mcp-", client.ClientId, StringComparison.Ordinal);
        Assert.Equal("Claude", client.ClientName);
        Assert.Equal([Redirect, "http://127.0.0.1:5000/cb"], client.RedirectUris);

        Assert.Equal("claude.example", (await portal.Links.RegisterClientAsync(null, [Redirect], Ct)).ClientName);
        Assert.Equal(100, (await portal.Links.RegisterClientAsync(new string('x', 300), [Redirect], Ct)).ClientName.Length);
        Assert.Equal("invalid_redirect_uri", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RegisterClientAsync("x", [], Ct))).Error);
        Assert.Equal("invalid_redirect_uri", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RegisterClientAsync("x", null, Ct))).Error);
        Assert.Equal("invalid_redirect_uri", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RegisterClientAsync("x", ["http://evil.example/"], Ct))).Error);
        Assert.Equal("invalid_redirect_uri", (await Assert.ThrowsAsync<OAuthException>(() =>
            portal.Links.RegisterClientAsync("x", [.. Enumerable.Range(0, 6).Select(i => $"https://a.example/{i}")], Ct))).Error);
    }

    [Fact]
    public async Task Requests_of_registered_clients_are_checked()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var client = await portal.Links.RegisterClientAsync("Claude", [Redirect], Ct);
        var challenge = Secrets.PkceChallenge(Verifier);

        var request = await portal.Links.ValidateRequestAsync(client.ClientId, Redirect, "code", challenge, "S256", Ct);
        Assert.Equal(new ConsentRequest(AppLinkKind.Assistant, "Claude", "claude.example"), request);
        Assert.Equal(AppLinkKind.Desktop, (await portal.Links.ValidateRequestAsync(SyncApi.DesktopClientId, "http://127.0.0.1:5000/cb", "code", challenge, "S256", Ct)).Kind);
        Assert.Equal("unauthorized_client", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ValidateRequestAsync("mcp-unknown", Redirect, "code", challenge, "S256", Ct))).Error);
        Assert.Equal("unauthorized_client", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ValidateRequestAsync(null, Redirect, "code", challenge, "S256", Ct))).Error);
        Assert.Equal("unauthorized_client", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ValidateRequestAsync(new string('x', 65), Redirect, "code", challenge, "S256", Ct))).Error);
        Assert.Equal("invalid_request", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ValidateRequestAsync(client.ClientId, Redirect + "x", "code", challenge, "S256", Ct))).Error);
        Assert.Equal("invalid_request", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ValidateRequestAsync(client.ClientId, null, "code", challenge, "S256", Ct))).Error);
        Assert.Equal("unsupported_response_type", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ValidateRequestAsync(client.ClientId, Redirect, "token", challenge, "S256", Ct))).Error);
    }

    [Fact]
    public async Task Only_organisations_that_turned_assistants_on_can_connect_one()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var client = await portal.Links.RegisterClientAsync("Claude", [Redirect], Ct);
        var challenge = Secrets.PkceChallenge(Verifier);

        var refused = await Assert.ThrowsAsync<PortalException>(() => portal.Links.CreateCodeAsync(member.Id, "x", Redirect, challenge, client.ClientId, Ct));
        Assert.Equal("AI assistants are not turned on for your organisation. Ask an owner to turn them on.", refused.Message);
        Assert.Equal(PortalErrorKind.Forbidden, (await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.SetMcpEnabledAsync(member.Id, true, Ct))).Kind);

        await portal.Organisations.SetMcpEnabledAsync(owner.Id, true, Ct);
        await portal.Organisations.SetMcpEnabledAsync(owner.Id, true, Ct);
        Assert.True((await portal.Organisations.GetAsync(owner.Id, Ct)).McpEnabled);
        Assert.True((await portal.Members.GetProfileAsync(member.Id, Ct)).AssistantsEnabled);

        // Any member may connect one, also without the right to link Cantibeam apps; it acts as that member.
        Assert.False(member.MayLinkApps);
        var (_, tokens) = await ConnectAsync(portal, member);
        var app = await portal.Links.AuthenticateAsync(tokens.AccessToken, Ct);
        Assert.Equal(new AppPrincipal(app!.LinkId, owner.OrganisationId, member.Id, AppLinkKind.Assistant), app);
        var listed = Assert.Single(await portal.Links.ListAsync(member.Id, Ct));
        Assert.Equal(("Claude", AppLinkKind.Assistant), (listed.DeviceName, listed.Kind));

        // Turning assistants off disconnects them at once; the desktop app stays linked.
        var (desktop, _) = await portal.LinkAppAsync(owner);
        await portal.Organisations.SetMcpEnabledAsync(owner.Id, false, Ct);
        Assert.Null(await portal.Links.AuthenticateAsync(tokens.AccessToken, Ct));
        Assert.Equal(desktop.LinkId, Assert.Single(await portal.Links.ListAsync(owner.Id, Ct)).Id);
        var actions = (await portal.Get<AuditLog>().ListAsync(owner.Id, Ct)).Select(e => e.Action).ToList();
        Assert.Contains(AuditAction.AssistantsTurnedOn, actions);
        Assert.Contains(AuditAction.AssistantsTurnedOff, actions);
    }

    [Fact]
    public async Task Assistant_tokens_are_bound_to_their_client_and_stop_when_assistants_are_turned_off()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await portal.Organisations.SetMcpEnabledAsync(owner.Id, true, Ct);
        var (client, tokens) = await ConnectAsync(portal, owner);
        var other = await portal.Links.RegisterClientAsync("Other", [Redirect], Ct);

        // A code is only exchanged by the client it was made for.
        var code = await portal.Links.CreateCodeAsync(owner.Id, "x", Redirect, Secrets.PkceChallenge(Verifier), client.ClientId, Ct);
        Assert.Equal("invalid_grant", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ExchangeCodeAsync(code, Verifier, Redirect, other.ClientId, Ct))).Error);
        var desktopCode = await portal.Links.CreateCodeAsync(owner.Id, "PC", "http://127.0.0.1:5000/cb", Secrets.PkceChallenge(Verifier), Ct);
        Assert.Equal("invalid_grant", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ExchangeCodeAsync(desktopCode, Verifier, "http://127.0.0.1:5000/cb", client.ClientId, Ct))).Error);
        Assert.Equal("invalid_client", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ExchangeCodeAsync("x", Verifier, Redirect, "mcp-unknown", Ct))).Error);

        // A refresh token is only used by its own client, and refusing another client does not use it up.
        Assert.Equal("invalid_client", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(tokens.RefreshToken, other.ClientId, Ct))).Error);
        Assert.Equal("invalid_client", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct))).Error);
        Assert.Equal("invalid_client", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(tokens.RefreshToken, null, Ct))).Error);
        var refreshed = await portal.Links.RefreshAsync(tokens.RefreshToken, client.ClientId, Ct);
        Assert.NotNull(await portal.Links.AuthenticateAsync(refreshed.AccessToken, Ct));

        // A desktop app's refresh token is not refreshed by an assistant either.
        var (_, desktopTokens) = await portal.LinkAppAsync(owner);
        Assert.Equal("invalid_client", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(desktopTokens.RefreshToken, client.ClientId, Ct))).Error);

        // The owner turns assistants off and on again: the old connection is gone for good.
        await portal.Organisations.SetMcpEnabledAsync(owner.Id, false, Ct);
        await portal.Organisations.SetMcpEnabledAsync(owner.Id, true, Ct);
        Assert.Equal("invalid_grant", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(refreshed.RefreshToken, client.ClientId, Ct))).Error);
    }

    [Fact]
    public async Task A_refresh_after_assistants_were_turned_off_by_the_database_is_refused()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await portal.Organisations.SetMcpEnabledAsync(owner.Id, true, Ct);
        var (client, tokens) = await ConnectAsync(portal, owner);

        // The switch is checked on every use, not only when the links are removed.
        await using (var db = portal.Portal.Unscoped())
        {
            await db.Organisations.Where(o => o.Id == owner.OrganisationId).ExecuteUpdateAsync(u => u.SetProperty(o => o.McpEnabled, false), Ct);
        }

        Assert.Null(await portal.Links.AuthenticateAsync(tokens.AccessToken, Ct));
        Assert.Equal("invalid_grant", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(tokens.RefreshToken, client.ClientId, Ct))).Error);
    }

    [Fact]
    public async Task Unused_clients_are_purged_but_clients_in_use_stay()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await portal.Organisations.SetMcpEnabledAsync(owner.Id, true, Ct);
        var (used, _) = await ConnectAsync(portal, owner);
        var unused = await portal.Links.RegisterClientAsync("Never used", [Redirect], Ct);

        Assert.Equal(0, await portal.Links.PurgeUnusedClientsAsync(Ct));
        portal.Clock.Advance(OAuthClient.UnusedLifetime + TimeSpan.FromDays(1));
        Assert.Equal(1, await portal.Links.PurgeUnusedClientsAsync(Ct));
        await using var db = portal.Portal.Unscoped();
        Assert.Equal(used.ClientId, Assert.Single(await db.OAuthClients.Select(c => c.ClientId).ToListAsync(Ct)));
        Assert.DoesNotContain(unused.ClientId, await db.OAuthClients.Select(c => c.ClientId).ToListAsync(Ct));
    }

    [Fact]
    public async Task The_planner_reads_the_library_as_the_member()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var songId = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Author = "John Newton", Lyrics = "Amazing grace, how sweet the sound", Translations = { ["Nederlands"] = "Genade" } }, Ct);
        await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Be Thou My Vision" }, Ct);
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Bible, "test.xml", new MemoryStream(Encoding.UTF8.GetBytes(BibleXml)), Ct);
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Media, "cross.png", new MemoryStream([1, 2, 3]), Ct);
        var planner = Planner(portal);

        Assert.Equal(songId, Assert.Single(await planner.SearchSongsAsync(owner.Id, "grace", Ct)).Id);
        Assert.Equal(2, (await planner.SearchSongsAsync(owner.Id, null, Ct)).Count);
        var song = await planner.GetSongAsync(owner.Id, songId, Ct);
        Assert.Equal(("Amazing Grace", "John Newton"), (song.Title, song.Author));
        Assert.Equal(["Nederlands"], song.Translations);
        Assert.Equal($"There is no song with id {Guid.Empty}.", (await Assert.ThrowsAsync<AssistantException>(() => planner.GetSongAsync(owner.Id, Guid.Empty, Ct))).Message);
        Assert.Equal("test.xml", Assert.Single(await planner.ListBiblesAsync(owner.Id, Ct)).Name);
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Media, "Welcome.pptx", new MemoryStream([1]), Ct); // A standard presentation is not listed.
        Assert.Equal("images/cross.png", Assert.Single(await planner.ListMediaAsync(owner.Id, Ct)).Name);

        // A user who is no member any more gets nothing.
        await Assert.ThrowsAsync<AssistantException>(() => planner.SearchSongsAsync(Guid.NewGuid(), null, Ct));
    }

    [Fact]
    public async Task The_planner_adds_new_songs_but_never_changes_one()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var existing = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Author = "John Newton", Lyrics = "Amazing grace" }, Ct);
        var planner = Planner(portal);

        var added = await planner.AddSongAsync(owner.Id, " 10,000 Reasons ", "Verse 1  \r\nBless the Lord\r\n\r\nChorus\r\nO my soul\r\n\r\n", "Matt Redman", "6016351", null,
            new Dictionary<string, string> { ["Nederlands"] = "Loof de Heer\r\n" }, Ct);
        Assert.Equal(("10,000 Reasons", "Matt Redman", "6016351"), (added.Title, added.Author, added.Ccli));
        Assert.Equal("Verse 1\nBless the Lord\n\nChorus\nO my soul", added.Lyrics);
        Assert.Equal(["Nederlands"], added.Translations);
        Assert.Equal("Loof de Heer", (await portal.Songs.GetAsync(owner.Id, added.Id, Ct)).Translations["Nederlands"]);
        Assert.Equal(2, (await planner.SearchSongsAsync(owner.Id, null, Ct)).Count);

        // The same title and author is refused and the song there stays as it was; another author is a new song.
        var same = await Assert.ThrowsAsync<AssistantException>(() => planner.AddSongAsync(owner.Id, "amazing grace", "Other words", "john newton", null, null, null, Ct));
        Assert.Contains(existing.ToString(), same.Message, StringComparison.Ordinal);
        Assert.Equal("Amazing grace", (await portal.Songs.GetAsync(owner.Id, existing, Ct)).Lyrics);
        await planner.AddSongAsync(owner.Id, "Amazing Grace", "Another tune", "Chris Tomlin", null, null, null, Ct);

        Assert.Equal("title is required.", (await Assert.ThrowsAsync<AssistantException>(() => planner.AddSongAsync(owner.Id, " ", "x", null, null, null, null, Ct))).Message);
        Assert.Equal("lyrics are required.", (await Assert.ThrowsAsync<AssistantException>(() => planner.AddSongAsync(owner.Id, "x", "\n", null, null, null, null, Ct))).Message);
        await Assert.ThrowsAsync<AssistantException>(() => planner.AddSongAsync(owner.Id, "x", new string('a', AssistantPlanner.MaxLyricsLength + 1), null, null, null, null, Ct));
        await Assert.ThrowsAsync<AssistantException>(() => planner.AddSongAsync(owner.Id, "x", "y", null, null, null, new Dictionary<string, string> { [" "] = "z" }, Ct));
        await Assert.ThrowsAsync<AssistantException>(() => planner.AddSongAsync(Guid.NewGuid(), "x", "y", null, null, null, null, Ct));
        Assert.Equal(3, (await planner.SearchSongsAsync(owner.Id, null, Ct)).Count);
    }

    [Fact]
    public async Task The_planner_creates_schedules_with_checked_items()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var songId = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Lyrics = "Amazing grace", Translations = { ["Nederlands"] = "Genade" } }, Ct);
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Bible, "test.xml", new MemoryStream(Encoding.UTF8.GetBytes(BibleXml)), Ct);
        var planner = Planner(portal);
        var date = new DateOnly(2027, 1, 3);

        var schedule = await planner.CreateScheduleAsync(owner.Id, date, "Morning service",
        [
            new AssistantItemSpec { Type = "countdown", Minutes = 5 },
            new AssistantItemSpec { Type = "text", Text = "Welcome\n\nPlease stand" },
            new AssistantItemSpec { Type = "song", SongId = songId, Translation = "nederlands", Verses = "1" },
            new AssistantItemSpec { Type = "bible", Reference = "John 3:16-17" },
            new AssistantItemSpec { Type = "countdown", Title = "Start", Until = "10:00", Text = "Starting in {time}" },
            new AssistantItemSpec { Type = "announcement", Title = "News", Text = "Coffee after the service" },
            new AssistantItemSpec { Type = "passage", Reference = "John 3:16", Bible = "TEST" },
        ], Ct);
        Assert.Equal(("2027-01-03", "Morning service", "draft"), (schedule.Date, schedule.Title, schedule.Status));
        Assert.Equal(["Countdown", "Welcome", "Amazing Grace: 1", "Start", "News"], schedule.Items.Where(i => i.Kind != "biblepassage").Select(i => i.Title));
        Assert.Equal(7, schedule.Items.Count);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], schedule.Items.Select(i => i.Position));
        var stored = await portal.Schedules.GetAsync(owner.Id, schedule.Id, Ct);
        Assert.Equal(("Nederlands", "1"), (((SongItem)stored.Items[2]).Translation, ((SongItem)stored.Items[2]).Verses));
        Assert.Null(stored.LockedBy);

        var empty = await planner.CreateScheduleAsync(owner.Id, date, "Evening", null, Ct);
        Assert.Empty(empty.Items);
        Assert.Equal(2, (await planner.ListSchedulesAsync(owner.Id, date, date, Ct)).Count);
        Assert.Equal(7, (await planner.ListSchedulesAsync(owner.Id, null, null, Ct)).Single(s => s.Id == schedule.Id).ItemCount);
        Assert.Equal(schedule.Items, (await planner.GetScheduleAsync(owner.Id, schedule.Id, Ct)).Items);
        Assert.Equal($"There is no schedule with id {Guid.Empty}.", (await Assert.ThrowsAsync<AssistantException>(() => planner.GetScheduleAsync(owner.Id, Guid.Empty, Ct))).Message);
    }

    [Fact]
    public async Task Wrong_items_are_all_reported_and_nothing_is_created()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var songId = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace" }, Ct);
        var planner = Planner(portal);

        var error = await Assert.ThrowsAsync<AssistantException>(() => planner.CreateScheduleAsync(owner.Id, new DateOnly(2027, 1, 3), "Service",
        [
            new AssistantItemSpec { Type = "song" },
            new AssistantItemSpec { Type = "song", SongId = Guid.Empty },
            new AssistantItemSpec { Type = "song", SongId = songId, Translation = "Klingon" },
            new AssistantItemSpec { Type = "bible", Reference = "nonsense" },
            new AssistantItemSpec { Type = "bible", Reference = "John 3:16" },
            new AssistantItemSpec { Type = "text" },
            new AssistantItemSpec { Type = "countdown" },
            new AssistantItemSpec { Type = "countdown", Until = "noon" },
            new AssistantItemSpec { Type = "image" },
            null!,
            new AssistantItemSpec { Type = "song", SongId = songId, Verses = "the first" },
        ], Ct));
        Assert.StartsWith("Nothing was changed. Item 1: songId is required.", error.Message, StringComparison.Ordinal);
        Assert.Contains($"Item 2: there is no song with id {Guid.Empty}.", error.Message, StringComparison.Ordinal);
        Assert.Contains("Item 3: 'Amazing Grace' has no translation 'Klingon'. It has no translations.", error.Message, StringComparison.Ordinal);
        Assert.Contains("Item 4: 'nonsense' is not a Bible reference", error.Message, StringComparison.Ordinal);
        Assert.Contains("Item 5: The library has no Bibles.", error.Message, StringComparison.Ordinal);
        Assert.Contains("Item 6: text is required.", error.Message, StringComparison.Ordinal);
        Assert.Contains("Item 7: give minutes", error.Message, StringComparison.Ordinal);
        Assert.Contains("Item 8: until 'noon' is not a time", error.Message, StringComparison.Ordinal);
        Assert.Contains("Item 9: type must be song, bible, text, countdown or overview.", error.Message, StringComparison.Ordinal);
        Assert.Contains("Item 10: type must be", error.Message, StringComparison.Ordinal);
        Assert.Contains("Item 11: verses 'the first' are not numbers", error.Message, StringComparison.Ordinal);
        Assert.Empty(await planner.ListSchedulesAsync(owner.Id, null, null, Ct));

        await Assert.ThrowsAsync<AssistantException>(() => planner.CreateScheduleAsync(owner.Id, new DateOnly(2027, 1, 3), "Service",
            [.. Enumerable.Range(0, AssistantPlanner.MaxItemsPerCall + 1).Select(_ => new AssistantItemSpec { Type = "text", Text = "x" })], Ct));
        await Assert.ThrowsAsync<AssistantException>(() => planner.CreateScheduleAsync(owner.Id, new DateOnly(2027, 1, 3), " ", null, Ct));
    }

    [Fact]
    public async Task A_bible_must_be_chosen_when_there_are_several()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Bible, "a.xml", new MemoryStream(Encoding.UTF8.GetBytes(BibleXml)), Ct);
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Bible, "broken.xml", new MemoryStream(Encoding.UTF8.GetBytes("<XMLBIBLE><BIBLEBOOK")), Ct);
        var planner = Planner(portal);
        var date = new DateOnly(2027, 1, 3);

        var choose = await Assert.ThrowsAsync<AssistantException>(() => planner.CreateScheduleAsync(owner.Id, date, "S", [new AssistantItemSpec { Type = "bible", Reference = "John 3:16" }], Ct));
        Assert.Contains("Choose a Bible: a.xml, broken.xml.", choose.Message, StringComparison.Ordinal);
        var broken = await Assert.ThrowsAsync<AssistantException>(() => planner.CreateScheduleAsync(owner.Id, date, "S", [new AssistantItemSpec { Type = "bible", Reference = "John 3:16", Bible = "broken.xml" }], Ct));
        Assert.Contains("The Bible broken.xml could not be read.", broken.Message, StringComparison.Ordinal);
        var missing = await Assert.ThrowsAsync<AssistantException>(() => planner.CreateScheduleAsync(owner.Id, date, "S", [new AssistantItemSpec { Type = "bible", Reference = "John 9:99", Bible = "a" }], Ct));
        Assert.Contains("'John 9:99' was not found in Test Bible.", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Items_are_added_and_moved_but_never_removed()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var planner = Planner(portal);
        var schedule = await planner.CreateScheduleAsync(owner.Id, new DateOnly(2027, 1, 3), "Service",
            [new AssistantItemSpec { Type = "text", Title = "A", Text = "a" }, new AssistantItemSpec { Type = "text", Title = "B", Text = "b" }], Ct);

        var added = await planner.AddItemsAsync(owner.Id, schedule.Id, [new AssistantItemSpec { Type = "text", Title = "First", Text = "x" }], 1, Ct);
        Assert.Equal(["First", "A", "B"], added.Items.Select(i => i.Title));
        added = await planner.AddItemsAsync(owner.Id, schedule.Id, [new AssistantItemSpec { Type = "text", Title = "Last", Text = "x" }], null, Ct);
        added = await planner.AddItemsAsync(owner.Id, schedule.Id, [new AssistantItemSpec { Type = "text", Title = "End", Text = "x" }], 99, Ct);
        added = await planner.AddItemsAsync(owner.Id, schedule.Id, [new AssistantItemSpec { Type = "text", Title = "Zero", Text = "x" }], 0, Ct);
        Assert.Equal(["Zero", "First", "A", "B", "Last", "End"], added.Items.Select(i => i.Title));

        var moved = await planner.MoveItemAsync(owner.Id, schedule.Id, 1, 6, Ct);
        Assert.Equal(["First", "A", "B", "Last", "End", "Zero"], moved.Items.Select(i => i.Title));
        Assert.Equal("Positions go from 1 to 6.", (await Assert.ThrowsAsync<AssistantException>(() => planner.MoveItemAsync(owner.Id, schedule.Id, 0, 1, Ct))).Message);
        await Assert.ThrowsAsync<AssistantException>(() => planner.MoveItemAsync(owner.Id, schedule.Id, 1, 7, Ct));
        Assert.Equal("Give at least one item to add.", (await Assert.ThrowsAsync<AssistantException>(() => planner.AddItemsAsync(owner.Id, schedule.Id, [], null, Ct))).Message);
        await Assert.ThrowsAsync<AssistantException>(() => planner.AddItemsAsync(owner.Id, schedule.Id, null, null, Ct));

        var updated = await planner.UpdateScheduleAsync(owner.Id, schedule.Id, new DateOnly(2027, 2, 7), " Evening ", "FINAL", Ct);
        Assert.Equal(("2027-02-07", "Evening", "final", 6), (updated.Date, updated.Title, updated.Status, updated.Items.Count));

        // Final is what the church computers show: an assistant changes nothing of it until it is a draft again.
        foreach (var change in new Func<Task>[]
                 {
                     () => planner.MoveItemAsync(owner.Id, schedule.Id, 1, 2, Ct),
                     () => planner.AddItemsAsync(owner.Id, schedule.Id, [new AssistantItemSpec { Type = "countdown", Minutes = 5 }], null, Ct),
                     () => planner.UpdateScheduleAsync(owner.Id, schedule.Id, null, "Another name", null, Ct),
                     () => planner.UpdateScheduleAsync(owner.Id, schedule.Id, null, "Another name", "final", Ct),
                 })
        {
            Assert.StartsWith("This schedule is ready (final)", (await Assert.ThrowsAsync<AssistantException>(change)).Message, StringComparison.Ordinal);
        }

        var same = await portal.Schedules.GetAsync(owner.Id, schedule.Id, Ct);
        Assert.Equal(("Evening", ScheduleStatus.Final, 6), (same.Title, same.Status, same.Items.Count));
        Assert.Null(same.LockedBy);
        updated = await planner.UpdateScheduleAsync(owner.Id, schedule.Id, null, null, "draft", Ct);
        Assert.Equal(("2027-02-07", "Evening", "draft"), (updated.Date, updated.Title, updated.Status));
        updated = await planner.UpdateScheduleAsync(owner.Id, schedule.Id, null, null, null, Ct);
        Assert.Equal("draft", updated.Status);
        Assert.Equal("status must be draft or final.", (await Assert.ThrowsAsync<AssistantException>(() => planner.UpdateScheduleAsync(owner.Id, schedule.Id, null, null, "deleted", Ct))).Message);
        Assert.Equal(6, updated.Items.Count);
        Assert.Null((await portal.Schedules.GetAsync(owner.Id, schedule.Id, Ct)).LockedBy);
    }

    [Fact]
    public async Task Schedules_being_edited_on_the_portal_are_left_alone()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var planner = Planner(portal);
        var schedule = await planner.CreateScheduleAsync(owner.Id, new DateOnly(2027, 1, 3), "Service", null, Ct);
        AssistantItemSpec[] item = [new AssistantItemSpec { Type = "text", Text = "x" }];

        Assert.True((await portal.Schedules.AcquireLockAsync(owner.Id, schedule.Id, Ct)).Acquired);
        Assert.Equal("You are editing this schedule on the portal. Save or cancel there first, then try again.",
            (await Assert.ThrowsAsync<AssistantException>(() => planner.AddItemsAsync(owner.Id, schedule.Id, item, null, Ct))).Message);
        var other = await Assert.ThrowsAsync<AssistantException>(() => planner.AddItemsAsync(member.Id, schedule.Id, item, null, Ct));
        Assert.EndsWith("is editing this schedule on the portal. Try again later.", other.Message, StringComparison.Ordinal);
        Assert.NotNull(Assert.Single(await planner.ListSchedulesAsync(member.Id, null, null, Ct)).BeingEditedBy);
        await portal.Schedules.ReleaseLockAsync(owner.Id, schedule.Id, Ct);

        Assert.Single((await planner.AddItemsAsync(member.Id, schedule.Id, item, null, Ct)).Items);
        await Assert.ThrowsAsync<AssistantException>(() => planner.AddItemsAsync(owner.Id, Guid.NewGuid(), item, null, Ct));
    }

    [Fact]
    public async Task A_full_schedule_refuses_more_items_and_keeps_its_own()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var planner = Planner(portal);
        var schedule = await planner.CreateScheduleAsync(owner.Id, new DateOnly(2027, 1, 3), "Service", null, Ct);
        var batch = Enumerable.Range(0, AssistantPlanner.MaxItemsPerCall).Select(_ => new AssistantItemSpec { Type = "text", Text = "x" }).ToList();
        for (var i = 0; i < ScheduleService.MaxItems / AssistantPlanner.MaxItemsPerCall; i++)
        {
            await planner.AddItemsAsync(owner.Id, schedule.Id, batch, null, Ct);
        }

        await Assert.ThrowsAsync<AssistantException>(() => planner.AddItemsAsync(owner.Id, schedule.Id, [batch[0]], null, Ct));
        var after = await portal.Schedules.GetAsync(owner.Id, schedule.Id, Ct);
        Assert.Equal(ScheduleService.MaxItems, after.Items.Count);
        Assert.Null(after.LockedBy);
    }

    [Fact]
    public async Task An_assistant_reads_the_song_statistics_of_a_period()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var planner = Planner(portal);
        var now = portal.Portal.Now;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        Assert.Empty((await planner.SongUsageAsync(owner.Id, null, null, Ct)).Songs);

        var (app, _) = await portal.LinkAppAsync(owner);
        await portal.Sync.SyncUsageAsync(app, new UsageSyncRequest(0,
        [
            new SongUseDto(Guid.NewGuid(), null, "Silent Night", "Mohr", "27333", "Public domain", now.AddDays(-10)),
            new SongUseDto(Guid.NewGuid(), null, "Silent Night", "Mohr", "27333", "Public domain", now.AddDays(-3)),
            new SongUseDto(Guid.NewGuid(), null, "Blessed Assurance", "Crosby", string.Empty, string.Empty, now.AddDays(-3)),
            new SongUseDto(Guid.NewGuid(), null, "Amazing Grace", "Newton", "22025", string.Empty, now.AddDays(-400)),
        ]), Ct);

        // Without dates: the last twelve months, as the Song statistics page starts with. Most used first.
        var year = await planner.SongUsageAsync(owner.Id, null, null, Ct);
        Assert.Equal((Iso(today.AddYears(-1).AddDays(1)), Iso(today), 3), (year.From, year.To, year.TotalUses));
        Assert.Equal(["Silent Night", "Blessed Assurance"], year.Songs.Select(s => s.Title));
        Assert.Equal(new AssistantSongUsage("Silent Night", "Mohr", "27333", "Public domain", 2, Iso(today.AddDays(-10)), Iso(today.AddDays(-3))), year.Songs[0]);

        // Both days of the period count.
        var day = await planner.SongUsageAsync(owner.Id, today.AddDays(-400), today.AddDays(-400), Ct);
        Assert.Equal("Amazing Grace", Assert.Single(day.Songs).Title);
        Assert.Equal(4, (await planner.SongUsageAsync(owner.Id, today.AddDays(-400), null, Ct)).TotalUses);
        Assert.Equal(1, (await planner.SongUsageAsync(owner.Id, null, today.AddDays(-5), Ct)).TotalUses);

        Assert.Equal("to must not be before from.",
            (await Assert.ThrowsAsync<AssistantException>(() => planner.SongUsageAsync(owner.Id, today, today.AddDays(-1), Ct))).Message);
        await Assert.ThrowsAsync<AssistantException>(() => planner.SongUsageAsync(owner.Id, null, DateOnly.MaxValue, Ct));
        await Assert.ThrowsAsync<AssistantException>(() => planner.SongUsageAsync(Guid.NewGuid(), null, null, Ct));
    }
}
