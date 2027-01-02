using Cantibeam.Core.Songs;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Organisations;

namespace Cantibeam.Portal.Tests;

public sealed class NoteAndSongTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Notes_go_to_members_or_oneself_and_are_marked_read()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var schedule = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        var note = await portal.Notes.SendAsync(owner.Id, member.Id, "Can you lead the songs?", schedule, cancellationToken: Ct);
        await portal.Notes.SendAsync(owner.Id, owner.Id, "Bring the candles", null, cancellationToken: Ct);

        Assert.Equal(1, await portal.Notes.UnreadCountAsync(member.Id, Ct));
        Assert.Equal(0, await portal.Notes.UnreadCountAsync(owner.Id, Ct));
        var received = Assert.Single(await portal.Notes.ListAsync(member.Id, cancellationToken: Ct));
        Assert.Equal(("Olivia Owner", "Mark Member", "2026-12-13 Advent"), (received.AuthorName, received.RecipientName, received.ScheduleTitle));
        Assert.True(received.ToMe);
        Assert.False(received.SentByMe);
        Assert.Equal(2, (await portal.Notes.ListAsync(owner.Id, cancellationToken: Ct)).Count);
        Assert.Single(await portal.Notes.ListAsync(owner.Id, schedule, Ct));

        await portal.Notes.MarkReadAsync(member.Id, note, Ct);
        Assert.Equal(0, await portal.Notes.UnreadCountAsync(member.Id, Ct));
        await portal.Notes.DeleteAsync(member.Id, note, Ct);
        await Assert.ThrowsAsync<PortalException>(() => portal.Notes.DeleteAsync(member.Id, note, Ct));
        Assert.Empty(await portal.Notes.ListAsync(member.Id, cancellationToken: Ct));
    }

    [Fact]
    public async Task A_note_to_someone_else_is_e_mailed_unless_they_turned_that_off()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        portal.Mail.Sent.Clear();
        var link = new Uri("https://portal.test/notes");

        await portal.Notes.SendAsync(owner.Id, owner.Id, "Bring the candles", null, link, cancellationToken: Ct);
        Assert.Empty(portal.Mail.Sent); // Not to oneself.

        await portal.Notes.SendAsync(owner.Id, member.Id, "Can you lead the songs?", null, link, cancellationToken: Ct);
        var sent = Assert.Single(portal.Mail.Sent);
        Assert.Equal(("member@example.org", "Olivia Owner wrote you a note", link), (sent.To, sent.Subject, sent.Link));
        Assert.StartsWith("Can you lead the songs?", sent.Text, StringComparison.Ordinal);
        Assert.Contains("turn them off under Profile", sent.Text, StringComparison.Ordinal);

        // In the recipient's own language.
        await portal.Members.UpdateProfileAsync(member.Id, "Mark Member", "nl", cancellationToken: Ct);
        await portal.Notes.SendAsync(owner.Id, member.Id, "Dank je", null, link, cancellationToken: Ct);
        Assert.Equal("Olivia Owner heeft je een notitie geschreven", portal.Mail.Sent[^1].Subject);

        await portal.Members.UpdateProfileAsync(member.Id, "Mark Member", null, false, cancellationToken: Ct);
        Assert.False((await portal.Members.GetProfileAsync(member.Id, Ct)).NoteMails);
        await portal.Notes.SendAsync(owner.Id, member.Id, "Quiet", null, link, cancellationToken: Ct);
        Assert.Equal(2, portal.Mail.Sent.Count);
        await portal.Members.UpdateProfileAsync(member.Id, "Mark Member", null, cancellationToken: Ct);
        Assert.False((await portal.Members.GetProfileAsync(member.Id, Ct)).NoteMails); // Left as it was.

        // A failing mail server does not lose the note.
        await portal.Members.UpdateProfileAsync(member.Id, "Mark Member", null, true, cancellationToken: Ct);
        portal.Mail.Failure = new System.Net.Sockets.SocketException();
        await portal.Notes.SendAsync(owner.Id, member.Id, "Still here", null, link, cancellationToken: Ct);
        portal.Mail.Failure = null;
        Assert.Contains(await portal.Notes.ListAsync(member.Id, cancellationToken: Ct), n => n.Text == "Still here");
    }

    [Fact]
    public async Task Note_mails_to_one_address_are_limited_per_day()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        portal.Mail.Sent.Clear();
        for (var i = 0; i <= Services.Mail.MailThrottle.NoteMailsPerAddressPerDay; i++)
        {
            await portal.Notes.SendAsync(owner.Id, member.Id, $"Note {i}", null, cancellationToken: Ct);
        }

        Assert.Equal(Services.Mail.MailThrottle.NoteMailsPerAddressPerDay, portal.Mail.Sent.Count);
        Assert.Equal(Services.Mail.MailThrottle.NoteMailsPerAddressPerDay + 1, (await portal.Notes.ListAsync(member.Id, cancellationToken: Ct)).Count);
    }

    [Fact]
    public async Task Notes_on_a_schedule_are_for_everyone_and_mailed_to_who_works_on_it()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var third = await portal.AddMemberAsync(owner, "third@example.org", "Theo Third");
        var schedule = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        portal.Mail.Sent.Clear();
        var link = new Uri("https://portal.test/schedules/" + schedule);

        await Assert.ThrowsAsync<PortalException>(() => portal.Notes.CommentAsync(member.Id, schedule, " ", cancellationToken: Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Notes.CommentAsync(member.Id, Guid.NewGuid(), "Hi", cancellationToken: Ct));
        var first = await portal.Notes.CommentAsync(member.Id, schedule, "Who reads the Bible passage?", link, cancellationToken: Ct);
        var sent = Assert.Single(portal.Mail.Sent); // Only the maker of the schedule; not the writer, not Theo.
        Assert.Equal(("owner@example.org", "Mark Member wrote a note on 2026-12-13 Advent", link), (sent.To, sent.Subject, sent.Link));

        await portal.Notes.CommentAsync(third.Id, schedule, "I will", link, cancellationToken: Ct);
        Assert.Equal(["owner@example.org", "member@example.org"], portal.Mail.Sent.Skip(1).Select(m => m.To).Order().Reverse());

        var comments = await portal.Notes.ListCommentsAsync(owner.Id, schedule, Ct);
        Assert.Equal(["Who reads the Bible passage?", "I will"], comments.Select(c => c.Text));
        Assert.Equal(("Mark Member", false), (comments[0].AuthorName, comments[0].Mine));
        Assert.True((await portal.Notes.ListCommentsAsync(member.Id, schedule, Ct))[0].Mine);

        // The writer may delete a note, and owners may; others may not.
        await Assert.ThrowsAsync<PortalException>(() => portal.Notes.DeleteCommentAsync(third.Id, first, Ct));
        await portal.Notes.DeleteCommentAsync(owner.Id, first, Ct);
        await portal.Notes.DeleteCommentAsync(third.Id, comments[1].Id, Ct);
        Assert.Empty(await portal.Notes.ListCommentsAsync(member.Id, schedule, Ct));

        // Another organisation cannot read them; they go with the schedule.
        var stranger = await portal.RegisterAsync("stranger@example.org", "Other");
        await Assert.ThrowsAsync<PortalException>(() => portal.Notes.ListCommentsAsync(stranger.Id, schedule, Ct));
        await portal.Notes.CommentAsync(owner.Id, schedule, "Last one", cancellationToken: Ct);
        await portal.Schedules.DeleteAsync(owner.Id, schedule, Ct);
        portal.Clock.Advance(Services.Planning.ScheduleService.TrashLifetime + TimeSpan.FromDays(1));
        await portal.Schedules.PurgeExpiredAsync(Ct);
        await using var db = portal.Portal.Unscoped();
        Assert.Equal(0, await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.ScheduleComments, Ct));
    }

    [Fact]
    public async Task Notes_are_checked()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var stranger = await portal.RegisterAsync("other@example.org", "Other");
        await Assert.ThrowsAsync<PortalException>(() => portal.Notes.SendAsync(owner.Id, owner.Id, "  ", null, cancellationToken: Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Notes.SendAsync(owner.Id, owner.Id, new string('x', 4001), null, cancellationToken: Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Notes.SendAsync(owner.Id, stranger.Id, "Hi", null, cancellationToken: Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Notes.SendAsync(owner.Id, owner.Id, "Hi", Guid.NewGuid(), cancellationToken: Ct));
    }

    [Theory]
    [InlineData("Amazing Grace", "amazing grace", true)]
    [InlineData("Amazing Grace", "Amazing Grace!", true)]
    [InlineData("Amazing Grace", "Amazng Grace", true)]
    [InlineData("Psalm 23", "Psalm 23 (Opwekking)", true)]
    [InlineData("Psalm 23", "Psalm 24", false)]
    [InlineData("Psalm 2", "Psalm 23", false)]
    [InlineData("Holy", "Holy holy holy", false)]
    [InlineData("Grace", "Amazing Grace", false)]
    [InlineData("Joy to the World", "Joyful, joyful", false)]
    [InlineData("", "Anything", false)]
    public void Titles_look_alike_despite_case_punctuation_and_a_typo(string a, string b, bool alike) =>
        Assert.Equal(alike, SongLibraryService.TitlesLookAlike(SongLibraryService.Normalise(a), SongLibraryService.Normalise(b)));

    [Fact]
    public async Task Similar_songs_are_found_by_title_and_first_line()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var grace = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Lyrics = "[Verse 1]\nAmazing grace, how sweet the sound\nthat saved a wretch like me" }, Ct);
        await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Holy, holy, holy", Lyrics = "Holy, holy, holy! Lord God Almighty" }, Ct);

        Assert.Equal(grace, Assert.Single(await portal.Songs.SimilarAsync(owner.Id, "amazing grace", null, Ct)).Id);
        Assert.Equal(grace, Assert.Single(await portal.Songs.SimilarAsync(owner.Id, "Grace", "\nAmazing grace, how sweet the sound", Ct)).Id);
        Assert.Empty(await portal.Songs.SimilarAsync(owner.Id, "Grace", "Amazing", Ct)); // Too short a line to tell.
        Assert.Empty(await portal.Songs.SimilarAsync(owner.Id, "Be Thou my vision", "Be Thou my vision, O Lord of my heart", Ct));

        // Both ways at once: one song, not two.
        Assert.Single(await portal.Songs.SimilarAsync(owner.Id, "Amazing Grace", "Amazing grace, how sweet the sound", Ct));
    }

    [Fact]
    public async Task Songs_are_added_found_edited_and_deleted()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Author = "John Newton", Ccli = "22025", Lyrics = "Amazing grace" }, Ct);
        await portal.Songs.SaveAsync(owner.Id, new Song { Title = "100% Grace_", Lyrics = "x" }, Ct);

        Assert.Equal(2, (await portal.Songs.SearchAsync(owner.Id, null, Ct)).Count);
        Assert.Equal("Amazing Grace", Assert.Single(await portal.Songs.SearchAsync(owner.Id, "newton", Ct)).Title);
        Assert.Single(await portal.Songs.SearchAsync(owner.Id, "22025", Ct));
        Assert.Single(await portal.Songs.SearchAsync(owner.Id, "100%", Ct));
        Assert.Single(await portal.Songs.SearchAsync(owner.Id, "grace_", Ct));

        // Words from the lyrics find a song too, after the songs found by their title, author or CCLI number.
        await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Be Thou My Vision", Lyrics = "Be thou my vision\nO Lord of my heart\nnaught be all else to me, save that thou art" }, Ct);
        await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Heart of Worship", Lyrics = "When the music fades" }, Ct);
        Assert.Equal(["Heart of Worship", "Be Thou My Vision"], (await portal.Songs.SearchAsync(owner.Id, "heart", Ct)).Select(s => s.Title));
        Assert.Equal("Be Thou My Vision", Assert.Single(await portal.Songs.SearchAsync(owner.Id, "lord heart", Ct)).Title);
        Assert.Equal(2, await portal.Songs.CountAsync(owner.Id, "heart", Ct));
        Assert.Equal(4, await portal.Songs.CountAsync(owner.Id, null, Ct));

        var song = await portal.Songs.GetAsync(owner.Id, id, Ct);
        song.Translations["Nederlands"] = "Verbazend";
        song.Title = "Amazing Grace (My Chains)";
        await portal.Songs.SaveAsync(owner.Id, song, Ct);
        var saved = await portal.Songs.GetAsync(owner.Id, id, Ct);
        Assert.Equal("Amazing Grace (My Chains)", saved.Title);
        Assert.Equal("Verbazend", saved.Translations["Nederlands"]);

        await portal.Songs.DeleteAsync(owner.Id, id, Ct);
        await Assert.ThrowsAsync<PortalException>(() => portal.Songs.GetAsync(owner.Id, id, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Songs.DeleteAsync(owner.Id, id, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Songs.SaveAsync(owner.Id, saved, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Songs.SaveAsync(owner.Id, new Song(), Ct));

        var stranger = await portal.RegisterAsync("other@example.org", "Other");
        Assert.Empty(await portal.Songs.SearchAsync(stranger.Id, null, Ct));
    }

    [Fact]
    public void Reformat_applies_to_lyrics_and_translations()
    {
        var song = new Song { Title = "T", Lyrics = "one\ntwo\nthree\nfour", Translations = { ["Nederlands"] = "een\ntwee\ndrie\nvier" } };
        var formatted = SongLibraryService.Reformat(song, 2, firstLineIsTitle: false);
        Assert.Equal("one\ntwo\n\nthree\nfour", formatted.Lyrics.ReplaceLineEndings("\n"));
        Assert.Equal("een\ntwee\n\ndrie\nvier", formatted.Translations["Nederlands"].ReplaceLineEndings("\n"));
        Assert.Equal("one\ntwo\nthree\nfour", song.Lyrics);
        Assert.Throws<PortalException>(() => SongLibraryService.Reformat(song, 0, false));
    }

    [Fact]
    public async Task Translating_needs_an_ai_service_and_uses_it()
    {
        await using var portal = await PortalFixture.CreateAsync(AllowLocalAi);
        var owner = await portal.RegisterAsync();
        var song = new Song { Title = "Song", Lyrics = "Verse 1\nHello world" };
        Assert.False(await portal.Songs.CanTranslateAsync(owner.Id, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Songs.TranslateAsync(owner.Id, song, "Dutch", Ct));

        using var ai = new FakeAiServer("Verse 1\nHallo wereld");
        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("Custom", "test", ai.BaseUrl, null), Ct);
        Assert.True(await portal.Songs.CanTranslateAsync(owner.Id, Ct));
        Assert.Equal("Verse 1\nHallo wereld", await portal.Songs.TranslateAsync(owner.Id, song, "Dutch", Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Songs.TranslateAsync(owner.Id, song, " ", Ct));

        ai.Reply = "Sure! Here it is.";
        var failed = await Assert.ThrowsAsync<PortalException>(() => portal.Songs.TranslateAsync(owner.Id, song, "Dutch", Ct));
        Assert.Equal("Translating did not work: {0}", failed.Message);
    }

    [Fact]
    public async Task An_owner_limits_the_ai_requests_of_a_day_and_may_name_a_lighter_model()
    {
        await using var portal = await PortalFixture.CreateAsync(AllowLocalAi);
        var owner = await portal.RegisterAsync();
        var song = new Song { Title = "Song", Lyrics = "Verse 1\nHello world" };
        using var ai = new FakeAiServer("Verse 1\nHallo wereld");
        await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("Custom", "test", ai.BaseUrl, null, DailyLimit: -1), Ct));
        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("Custom", "test", ai.BaseUrl, null, " small ", 2), Ct);
        var view = await portal.Organisations.GetAsync(owner.Id, Ct);
        Assert.Equal(("small", 2, 0), (view.AiLightModel, view.AiDailyLimit, view.AiUsedToday));

        // Two requests fit in the day; the third is refused without reaching the service.
        await portal.Songs.TranslateAsync(owner.Id, song, "Dutch", Ct);
        await portal.Songs.TranslateAsync(owner.Id, song, "Dutch", Ct);
        var refused = await Assert.ThrowsAsync<PortalException>(() => portal.Songs.TranslateAsync(owner.Id, song, "Dutch", Ct));
        Assert.StartsWith("Your organisation has used all its AI requests for today.", refused.Message, StringComparison.Ordinal);
        Assert.Equal(["test", "test"], ai.Models); // translating asks the ordinary model
        Assert.Equal(2, (await portal.Organisations.GetAsync(owner.Id, Ct)).AiUsedToday);
        Assert.True(await portal.Songs.CanTranslateAsync(owner.Id, Ct)); // still offered: the limit says why it does not work

        // The next day counts again; suggesting songs asks the lighter model.
        portal.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0, (await portal.Organisations.GetAsync(owner.Id, Ct)).AiUsedToday);
        await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Lyrics = "Amazing grace" }, Ct);
        ai.Reply = """{"songs":[{"id":1,"score":9,"reason":"Grace."}]}""";
        Assert.Single(await portal.Songs.SuggestAsync(owner.Id, "Grace", null, cancellationToken: Ct));
        Assert.Equal("small", ai.Models[^1]);
        Assert.Equal(1, (await portal.Organisations.GetAsync(owner.Id, Ct)).AiUsedToday);

        // Settings saved without them keep the limit and the lighter model; 0 lifts the limit.
        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("Custom", "test", ai.BaseUrl, null), Ct);
        view = await portal.Organisations.GetAsync(owner.Id, Ct);
        Assert.Equal(("small", 2), (view.AiLightModel, view.AiDailyLimit));
        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("Custom", "test", ai.BaseUrl, null, string.Empty, 0), Ct);
        ai.Reply = "Verse 1\nHallo wereld";
        for (var i = 0; i < 3; i++)
        {
            await portal.Songs.TranslateAsync(owner.Id, song, "Dutch", Ct);
        }
    }

    [Fact]
    public async Task Songs_of_the_library_are_suggested_for_a_theme_by_the_ai_service()
    {
        await using var portal = await PortalFixture.CreateAsync(AllowLocalAi);
        var owner = await portal.RegisterAsync();
        Assert.False(await portal.Songs.HasAiAsync(owner.Id, Ct));
        using var ai = new FakeAiServer("""{"songs":[{"id":2,"score":9,"reason":"Zingt over genade."},{"id":7,"score":10,"reason":"Not in the library."}]}""");
        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("Custom", "test", ai.BaseUrl, null), Ct);
        Assert.True(await portal.Songs.HasAiAsync(owner.Id, Ct));

        // An empty library is not sent anywhere.
        Assert.Empty(await portal.Songs.SuggestAsync(owner.Id, "Grace", null, cancellationToken: Ct));

        await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Holy, holy, holy", Lyrics = "Holy, holy, holy! Lord God Almighty" }, Ct);
        var grace = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Author = "John Newton", SongBook = "Hymns", SongNumber = "12", Lyrics = "Verse 1\nAmazing grace, how sweet the sound" }, Ct);
        var removed = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Gone", Lyrics = "Gone" }, Ct);
        await portal.Songs.DeleteAsync(owner.Id, removed, Ct);

        // Songs go by title, so the second is "Holy, holy, holy"; what is not in the library never comes back.
        var found = Assert.Single(await portal.Songs.SuggestAsync(owner.Id, " Holiness ", "for children", "nl", Ct));
        Assert.Equal(("Holy, holy, holy", "Zingt over genade."), (found.Song.Title, found.Reason));
        ai.Reply = """{"songs":[{"id":1,"score":8,"reason":"Fits."}]}""";
        found = Assert.Single(await portal.Songs.SuggestAsync(owner.Id, "Grace", null, cancellationToken: Ct));
        Assert.Equal((grace, "Hymns 12", "John Newton"), (found.Song.Id, found.Song.Reference, found.Song.Author));

        // A theme is needed, of a sensible length; and an answer that is no list says so.
        await Assert.ThrowsAsync<PortalException>(() => portal.Songs.SuggestAsync(owner.Id, " ", null, cancellationToken: Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Songs.SuggestAsync(owner.Id, new string('x', 201), null, cancellationToken: Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Songs.SuggestAsync(owner.Id, "Grace", new string('x', 501), cancellationToken: Ct));
        ai.Reply = "Sure! Here it is.";
        var failed = await Assert.ThrowsAsync<PortalException>(() => portal.Songs.SuggestAsync(owner.Id, "Grace", null, cancellationToken: Ct));
        Assert.Equal("Suggesting songs did not work: {0}", failed.Message);

        // Without an AI service it says where to set one up.
        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings(string.Empty, string.Empty, string.Empty, null), Ct);
        var none = await Assert.ThrowsAsync<PortalException>(() => portal.Songs.SuggestAsync(owner.Id, "Grace", null, cancellationToken: Ct));
        Assert.StartsWith("Suggesting songs needs an AI service.", none.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ai_servers_on_the_portals_own_network_are_refused_unless_allowed()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        foreach (var address in new[] { "http://127.0.0.1:11434/v1", "http://169.254.169.254/latest", "http://[::1]/v1", "http://ollama/v1", "http://ai.internal/v1", "http://10.0.0.5/v1" })
        {
            await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("Custom", "m", address, null), Ct));
        }
    }

    internal static void AllowLocalAi(Dictionary<string, string?> settings) => settings["Portal:AllowPrivateAiAddresses"] = "true";
}
