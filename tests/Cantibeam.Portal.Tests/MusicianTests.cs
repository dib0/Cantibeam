using Bunit;
using Cantibeam.Core.Songs;
using Cantibeam.Mobile.Ui.Services;
using Cantibeam.Portal.Components.Pages;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Mobile;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Components;

namespace Cantibeam.Portal.Tests;

/// <summary>What musicians get with a song: links to listen to it, kept with the song on the portal, and their own view of its chords.</summary>
public sealed class MusicianTests
{
    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    [Fact]
    public async Task Links_are_saved_as_web_addresses_and_an_older_app_does_not_clear_them()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Lyrics = "Line", Links = "youtu.be/abc\r\nhttps://open.spotify.com/track/1" }, Ct);
        Assert.Equal("https://youtu.be/abc\nhttps://open.spotify.com/track/1", (await portal.Songs.GetAsync(owner.Id, id, Ct)).Links);

        var refused = await Assert.ThrowsAsync<PortalException>(() =>
            portal.Songs.SaveAsync(owner.Id, new Song { SyncId = id, Title = "Amazing Grace", Lyrics = "Line", Links = "https://youtu.be/abc\njavascript:alert(1)" }, Ct));
        Assert.Equal(("This is not a web address: {0}", "javascript:alert(1)"), (refused.Message, refused.Arguments[0]));

        var (app, _) = await portal.LinkAppAsync(owner, "Church PC");
        var song = await portal.Songs.GetAsync(owner.Id, id, Ct);
        var now = portal.Portal.Now;

        // An app from before the links does not send them: the portal keeps them.
        await portal.Sync.SyncSongsAsync(app, new SongSyncRequest(0, [SongDto.From(song) with { Title = "Amazing Grace (new)", Links = null, Modified = now.AddMinutes(1) }], []), Ct);
        var kept = await portal.Songs.GetAsync(owner.Id, id, Ct);
        Assert.Equal(("Amazing Grace (new)", "https://youtu.be/abc\nhttps://open.spotify.com/track/1"), (kept.Title, kept.Links));

        // A newer app changes them, and only web addresses come in.
        await portal.Sync.SyncSongsAsync(app, new SongSyncRequest(0, [SongDto.From(song) with { Links = "https://vimeo.com/1\nfile:///c:/x", Modified = now.AddMinutes(2) }], []), Ct);
        Assert.Equal("https://vimeo.com/1", (await portal.Songs.GetAsync(owner.Id, id, Ct)).Links);
        await portal.Sync.SyncSongsAsync(app, new SongSyncRequest(0, [SongDto.From(song) with { Links = string.Empty, Modified = now.AddMinutes(3) }], []), Ct);
        Assert.Equal(string.Empty, (await portal.Songs.GetAsync(owner.Id, id, Ct)).Links);
        Assert.Equal(string.Empty, (SongDto.From(song) with { Links = null }).ToSong().Links);
    }

    [Fact]
    public async Task Links_are_edited_on_the_song_page_and_go_to_the_phone()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Lyrics = "Line", Key = "G" }, Ct);
        using var context = ComponentTests.Context(portal, owner);

        IRenderedComponent<IComponent> page = context.Render<SongEdit>(p => p.Add(x => x.Id, id));
        page.WaitForAssertion(() => Assert.NotNull(page.Find("#links")));
        page.Find("#links").Change("see YouTube");
        page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.Contains("This is not a web address: see YouTube", page.Markup, StringComparison.Ordinal));
        page.Find("#links").Change("youtu.be/abc\nhttps://www.youtube.com/watch?v=def");
        page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.Contains("The song was saved.", page.Markup, StringComparison.Ordinal));
        Assert.Equal("https://youtu.be/abc\nhttps://www.youtube.com/watch?v=def", (await portal.Songs.GetAsync(owner.Id, id, Ct)).Links);

        // The phone gets them with the song, and with the song in a schedule.
        var planner = portal.Get<MemberPlanner>();
        Assert.Equal(["https://youtu.be/abc", "https://www.youtube.com/watch?v=def"], (await planner.SongAsync(owner.Id, id, Ct)).Links);
        var schedule = await planner.CreateScheduleAsync(owner.Id, new NewScheduleRequest(new DateOnly(2027, 3, 7), "Morning service"), Ct);
        var detail = await planner.AddItemAsync(owner.Id, schedule.Id, new NewItemRequest("song", SongId: id), Ct);
        Assert.Equal(["https://youtu.be/abc", "https://www.youtube.com/watch?v=def"], detail.Items[0].Links);
        detail = await planner.AddItemAsync(owner.Id, schedule.Id, new NewItemRequest("text", Title: "Welcome", Text: "Hello"), Ct);
        Assert.Null(detail.Items[1].Links);

        // A portal from before the links sends none.
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize(
            """{"id":"00000000-0000-0000-0000-000000000001","title":"T","author":"","ccli":"","copyright":"","reference":"","key":"","capo":"","notes":"","sections":[],"translations":[]}""",
            MemberJsonContext.Default.MemberSongDetailDto)!.Links);
    }

    [Fact]
    public async Task Capitals_and_spelling_are_checked_with_the_organisations_own_words()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Songs.SaveAsync(owner.Id, new Song
        {
            Title = "grote god", Lyrics = "Verse 1\nG       C\ngrote god, wij loven u\nonze vader",
            Translations = new Dictionary<string, string>(StringComparer.Ordinal) { ["English"] = "holy god, i praise" },
        }, Ct);
        using var context = ComponentTests.Context(portal, owner);

        // An owner adds the church's own words on the Organisation page.
        IRenderedComponent<IComponent> organisation = context.Render<Organisation>();
        organisation.WaitForAssertion(() => Assert.Contains("God, Heer, Jezus", organisation.Find("#standard-words").TextContent, StringComparison.Ordinal));
        organisation.Find("#own-words").Change("Vader");
        organisation.Find("#own-words").Closest("form")!.Submit();
        organisation.WaitForAssertion(() => Assert.Contains("The settings were saved.", organisation.Markup, StringComparison.Ordinal));
        Assert.Equal(("Vader", "en"), await portal.Songs.OwnWordsAsync(owner.Id, Ct));

        // The song editor writes the words of both lists as they are there; saving keeps it.
        IRenderedComponent<IComponent> page = context.Render<SongEdit>(p => p.Add(x => x.Id, id));
        page.WaitForAssertion(() => Assert.Equal("grote god", page.Find("#title").GetAttribute("value")));
        page.Find("#correct-words").Click();
        page.WaitForAssertion(() => Assert.Contains("Corrected: god → God (3×), i → I, vader → Vader. Save to keep it.", page.Markup, StringComparison.Ordinal));
        Assert.Equal("grote God", page.Find("#title").GetAttribute("value"));
        page.Find("#correct-words").Click();
        page.WaitForAssertion(() => Assert.Contains("Every word is written as in the word list.", page.Markup, StringComparison.Ordinal));
        page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.Contains("The song was saved.", page.Markup, StringComparison.Ordinal));
        var saved = await portal.Songs.GetAsync(owner.Id, id, Ct);
        Assert.Equal(("grote God", "Verse 1\nG       C\ngrote God, wij loven u\nonze Vader", "holy God, I praise"), (saved.Title, saved.Lyrics, saved.Translations["English"]));
    }

    [Fact]
    public void A_musician_keeps_key_and_capo_for_each_song_and_numbers_and_columns_for_all()
    {
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        var views = new SheetViews();
        Assert.Equal(new SheetView(), views.Of(first));

        views.Keep(first, new SheetView(Transpose: 2, Capo: 3, Numbers: true));
        views.Keep(second, new SheetView(Transpose: -1, Columns: true));
        Assert.Equal(new SheetView(2, 3, false, true), views.Of(first));
        Assert.Equal(-1, views.Of(first).Shift);
        Assert.Equal(new SheetView(-1, 0, false, true), views.Of(second));
        Assert.Equal(new SheetView(Columns: true), views.Of(Guid.NewGuid()));
        Assert.Equal(new SheetView(Columns: true), views.Of(null));

        // The same key an octave up is the same key; too high a capo is the highest one.
        views.Keep(first, new SheetView(Transpose: 14, Capo: 40, Numbers: true, Columns: true));
        Assert.Equal(new SheetView(2, SheetView.MaxCapo, true, true), views.Of(first));
        views.Keep(first, new SheetView(Transpose: 7));
        Assert.Equal(-5, views.Of(first).Transpose);
        views.Keep(null, new SheetView(Transpose: 3, Numbers: true)); // A song of no library: only what holds for every song.
        Assert.Equal(new SheetView(-5, 0, true, false), views.Of(first));

        // Kept as text, and read back; a song set back to how it is written is forgotten.
        var read = SheetViews.Read(views.Write());
        Assert.Equal(views.Of(first), read.Of(first));
        Assert.Equal(views.Of(second), read.Of(second));
        read.Keep(second, new SheetView(Numbers: true));
        Assert.DoesNotContain(second.ToString("N"), read.Write(), StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => views.Keep(first, null!));

        // Text that is not understood is left out, and only the songs last changed are kept.
        Assert.Equal(new SheetView(), SheetViews.Read(null).Of(first));
        var odd = SheetViews.Read($"c|{first:N}:2:1|{first:N}:5:5|nothing|{second:N}:99:0|{Guid.NewGuid():N}:1:77|{Guid.NewGuid():N}:x:1|a:b");
        Assert.Equal(new SheetView(2, 1, false, true), odd.Of(first));
        Assert.Equal(new SheetView(Columns: true), odd.Of(second));
        var many = new SheetViews();
        var songs = Enumerable.Range(0, SheetViews.MaxSongs + 5).Select(_ => Guid.NewGuid()).ToList();
        songs.ForEach(s => many.Keep(s, new SheetView(Transpose: 1)));
        Assert.Equal(0, many.Of(songs[0]).Transpose);
        Assert.Equal(1, many.Of(songs[^1]).Transpose);
        Assert.Equal(SheetViews.MaxSongs + 1, many.Write().Split('|').Length);
    }
}
