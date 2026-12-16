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
        var note = await portal.Notes.SendAsync(owner.Id, member.Id, "Can you lead the songs?", schedule, Ct);
        await portal.Notes.SendAsync(owner.Id, owner.Id, "Bring the candles", null, Ct);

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
    public async Task Notes_are_checked()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var stranger = await portal.RegisterAsync("other@example.org", "Other");
        await Assert.ThrowsAsync<PortalException>(() => portal.Notes.SendAsync(owner.Id, owner.Id, "  ", null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Notes.SendAsync(owner.Id, owner.Id, new string('x', 4001), null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Notes.SendAsync(owner.Id, stranger.Id, "Hi", null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Notes.SendAsync(owner.Id, owner.Id, "Hi", Guid.NewGuid(), Ct));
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
