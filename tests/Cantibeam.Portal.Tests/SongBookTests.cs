using Bunit;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Components.Pages;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Components;

namespace Cantibeam.Portal.Tests;

/// <summary>Song book and number on the portal: synced, searched as "opw 733", edited and listed.</summary>
public sealed class SongBookTests
{
    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    [Fact]
    public async Task Book_and_number_sync_and_an_older_app_does_not_clear_them()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var (app, _) = await portal.LinkAppAsync(owner, "Church PC");
        var id = Guid.NewGuid();
        var now = portal.Portal.Now;
        var song = new Song { SyncId = id, Title = "Heer, wijs mij Uw weg", Lyrics = "Line", SongBook = "Opwekking", SongNumber = "733", Modified = now };

        await portal.Sync.SyncSongsAsync(app, new SongSyncRequest(0, [SongDto.From(song)], []), Ct);
        Assert.Equal("Opwekking 733", (await portal.Songs.GetAsync(owner.Id, id, Ct)).Reference);

        // An app from before song books sends neither field: the portal keeps them.
        var older = SongDto.From(song) with { Title = "Heer, wijs mij Uw weg (new)", SongBook = null, SongNumber = null, Modified = now.AddMinutes(1) };
        await portal.Sync.SyncSongsAsync(app, new SongSyncRequest(0, [older], []), Ct);
        var kept = await portal.Songs.GetAsync(owner.Id, id, Ct);
        Assert.Equal(("Heer, wijs mij Uw weg (new)", "Opwekking 733"), (kept.Title, kept.Reference));

        // A newer app that empties them does clear them.
        var cleared = SongDto.From(song) with { SongBook = string.Empty, SongNumber = string.Empty, Modified = now.AddMinutes(2) };
        await portal.Sync.SyncSongsAsync(app, new SongSyncRequest(0, [cleared], []), Ct);
        Assert.Equal(string.Empty, (await portal.Songs.GetAsync(owner.Id, id, Ct)).Reference);
    }

    [Fact]
    public async Task Songs_are_found_by_book_and_number_and_the_books_are_suggested()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var opw = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Heer, wijs mij Uw weg", Lyrics = "Line", SongBook = " Opwekking ", SongNumber = " 733" }, Ct);
        var psalm = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Als een hert", Lyrics = "Line", SongBook = "Psalmen", SongNumber = "42" }, Ct);
        await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Song 733 words", Lyrics = "Line" }, Ct);

        var found = await portal.Songs.SearchAsync(owner.Id, "opw 733", Ct);
        Assert.Equal(opw, found[0].Id);
        Assert.Equal("Opwekking 733", found[0].Reference);
        Assert.Equal([psalm], (await portal.Songs.SearchAsync(owner.Id, "ps 42", Ct)).Select(s => s.Id));
        Assert.Equal(opw, (await portal.Songs.SearchAsync(owner.Id, "733", Ct))[0].Id);
        Assert.Equal(["Opwekking", "Psalmen"], (await portal.Songs.SongBooksAsync(owner.Id, Ct)).Order());

        var assistant = await portal.Get<Services.Assistants.AssistantPlanner>().SearchSongsAsync(owner.Id, "opw 733", Ct);
        Assert.Equal("Opwekking 733", assistant[0].Songbook);
    }

    [Fact]
    public async Task Book_and_number_are_edited_and_listed_on_the_pages()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Heer, wijs mij Uw weg", Lyrics = "Line", SongBook = "Opwekking" }, Ct);
        using var context = ComponentTests.Context(portal, owner);

        IRenderedComponent<IComponent> page = context.Render<SongEdit>(p => p.Add(x => x.Id, id));
        page.WaitForAssertion(() => Assert.Equal("Opwekking", page.Find("#song-book").GetAttribute("value")));
        Assert.Contains(page.FindAll("#song-books option"), o => o.GetAttribute("value") == "Opwekking");
        page.Find("#song-number").Change("733");
        page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        for (var i = 0; i < 100 && (await portal.Songs.GetAsync(owner.Id, id, Ct)).SongNumber != "733"; i++)
        {
            await Task.Delay(50, Ct);
        }

        Assert.Equal("733", (await portal.Songs.GetAsync(owner.Id, id, Ct)).SongNumber);

        IRenderedComponent<IComponent> list = context.Render<Songs>();
        list.WaitForAssertion(() => Assert.Contains("· Opwekking 733", list.Markup, StringComparison.Ordinal));
    }
}
