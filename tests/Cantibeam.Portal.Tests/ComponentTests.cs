using AngleSharp.Dom;
using Bunit;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Api;
using Cantibeam.Portal.Components.Pages;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Components.Ui;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.ViewModels;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Tests;

/// <summary>The interactive pages, clicked through as a user would (rendered with bUnit on the real services).</summary>
public sealed class ComponentTests
{
    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    /// <summary>The Add button of the editor panel that holds <paramref name="field"/>.</summary>
    private static IElement PanelButton(IRenderedComponent<IComponent> page, string field) =>
        page.FindAll("details.panel").Single(p => p.QuerySelector(field) is not null)
            .QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Add");

    /// <summary>A bUnit context whose pages talk to <paramref name="portal"/> as <paramref name="user"/>.</summary>
    internal static BunitContext Context(PortalFixture portal, PortalUser user)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var services = context.Services;
        services.AddSingleton<Microsoft.AspNetCore.Components.Forms.AntiforgeryStateProvider>(new TestAntiforgery());
        services.AddSingleton(FixedAuthentication.For(user));
        services.AddSingleton(portal.Schedules);
        services.AddSingleton(portal.Songs);
        services.AddSingleton(portal.Notes);
        services.AddSingleton(portal.Get<Cantibeam.Portal.Services.Chat.ChatService>());
        services.AddSingleton(portal.Get<Cantibeam.Portal.Services.Chat.ChatSafety>());
        services.AddSingleton(portal.Sharing);
        services.AddSingleton(portal.Roles);
        services.AddSingleton(portal.Availability);
        services.AddSingleton(portal.Proposals);
        services.AddSingleton(portal.SongNotes);
        services.AddSingleton(portal.Members);
        services.AddSingleton(portal.Organisations);
        services.AddSingleton(portal.Links);
        services.AddSingleton(portal.Get<Cantibeam.Portal.Services.Security.AuditLog>());
        services.AddSingleton(portal.Library);
        services.AddSingleton(portal.Portal);
        services.AddSingleton(portal.Get<IOptions<PortalOptions>>());
        services.AddScoped<Cantibeam.Portal.Infrastructure.OpenReports>();
        services.AddPortalViewModels();
        return context;
    }

    private static IElement Button(IRenderedComponent<IComponent> page, string text) =>
        page.FindAll("button").First(b => b.TextContent.Trim() == text);

    // Timers on the editing page (autosave, toasts) can render between finding an element and using it; a stale
    // element is found again and the action repeated.
    private static void Retry(IRenderedComponent<IComponent> page, Action action) => page.WaitForAssertion(action);

    private static IElement Labelled(IRenderedComponent<IComponent> page, string label) =>
        page.FindAll("button").First(b => b.GetAttribute("aria-label") == label);

    [Fact]
    public async Task Standard_presentations_are_added_kept_and_taken_over_in_the_editor()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var day = new DateOnly(2026, 12, 24);
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Media, "Welcome.pptx", new MemoryStream([1, 2]), Ct);
        var id = await portal.Schedules.CreateAsync(owner.Id, day, "Christmas Eve", cancellationToken: Ct);
        var locked = await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct);
        var welcome = await portal.Schedules.AddStandardPresentationAsync(owner.Id, id, "presentations/Welcome.pptx", Ct);
        var own = await portal.Schedules.AddFileAsync(owner.Id, id, new MemoryStream([3]), "Collection.pdf", null, Ct);
        await portal.Schedules.SaveAsync(owner.Id, id, locked.Version, day, "Christmas Eve", Cantibeam.Sync.Contracts.ScheduleStatus.Draft, [welcome, own], Ct);
        await portal.Schedules.ReleaseLockAsync(owner.Id, id, Ct);
        await portal.Library.ReplacePresentationAsync(owner.Id, "presentations/Welcome.pptx", "new.pptx", new MemoryStream([4, 5, 6]), Ct);

        using var context = Context(portal, owner);
        IRenderedComponent<IComponent> page = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
        page.WaitForAssertion(() => Assert.Contains("The standard presentation is different. Choose Edit to take it over.", page.Markup, StringComparison.Ordinal));

        // A presentation of this service is kept for later ones, without editing the schedule.
        Retry(page, () => Labelled(page, "Save Collection.pdf as a standard presentation").Click());
        page.WaitForAssertion(() => Assert.Contains("Collection.pdf is a standard presentation now.", page.Markup, StringComparison.Ordinal));
        Assert.Equal(2, (await portal.Library.ListPresentationsAsync(owner.Id, Ct)).Count);
        Assert.DoesNotContain(page.FindAll("button"), b => b.GetAttribute("aria-label") == "Save Collection.pdf as a standard presentation");

        // The replaced one is taken over while editing; the list in the panel adds another copy.
        Retry(page, () => Button(page, "Edit").Click());
        page.WaitForAssertion(() => Assert.NotNull(page.Find("#standard-presentations")));
        Retry(page, () => Labelled(page, "Use the standard presentation for Welcome.pptx").Click());
        page.WaitForAssertion(() => Assert.Contains("Welcome.pptx now has the standard presentation.", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("standard presentation is different", page.Markup, StringComparison.Ordinal);
        Retry(page, () => Labelled(page, "Add Collection.pdf").Click());
        page.WaitForAssertion(() => Assert.Contains("Collection.pdf was added.", page.Markup, StringComparison.Ordinal));
        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll("ol.item-list > li.item").Count));
        Retry(page, () => Button(page, "Done").Click());
        page.WaitForAssertion(() => Assert.Equal(3, portal.Schedules.GetAsync(owner.Id, id, Ct).GetAwaiter().GetResult().Files.Count));

        // The other way round: the schedule's own version takes the place of the standard presentation.
        await portal.Library.ReplacePresentationAsync(owner.Id, "presentations/Welcome.pptx", "other.pptx", new MemoryStream([7]), Ct);
        IRenderedComponent<IComponent> again = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
        again.WaitForAssertion(() => Assert.Contains("Replace the standard presentation with this one", again.Markup, StringComparison.Ordinal));
        Retry(again, () => Labelled(again, "Replace the standard presentation with Welcome.pptx").Click());
        again.WaitForAssertion(() => Assert.Contains("Welcome.pptx is the standard presentation now.", again.Markup, StringComparison.Ordinal));
        Assert.Equal(3, (await portal.Library.ListPresentationsAsync(owner.Id, Ct)).Single(f => f.Name == "presentations/Welcome.pptx").Size);
    }

    [Fact]
    public async Task A_song_corrected_in_the_library_is_offered_for_update()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var songId = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Silent Night", Lyrics = "Silent nigth" }, Ct);
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 24), "Christmas Eve", cancellationToken: Ct);
        var locked = await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct);
        await portal.Schedules.SaveAsync(owner.Id, id, locked.Version, new DateOnly(2026, 12, 24), "Christmas Eve", Cantibeam.Sync.Contracts.ScheduleStatus.Draft,
            [new Cantibeam.Core.Schedules.SongItem(await portal.Songs.GetAsync(owner.Id, songId, Ct))], Ct);
        await portal.Schedules.ReleaseLockAsync(owner.Id, id, Ct);
        var song = await portal.Songs.GetAsync(owner.Id, songId, Ct);
        song.Lyrics = "Silent night";
        await portal.Songs.SaveAsync(owner.Id, song, Ct);

        using var context = Context(portal, owner);
        IRenderedComponent<IComponent> page = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
        page.WaitForAssertion(() => Assert.Contains("The song in the library is different. Choose Edit to take it over.", page.Markup, StringComparison.Ordinal));
        Retry(page, () => Button(page, "Edit").Click());
        page.WaitForAssertion(() => Assert.NotNull(page.FindAll("button").FirstOrDefault(b => b.GetAttribute("aria-label") == "Use the library version of Silent Night")));
        Retry(page, () => Labelled(page, "Use the library version of Silent Night").Click());
        page.WaitForAssertion(() => Assert.Contains("Silent Night now has the library version.", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("library is different", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tasks_are_answered_days_away_noted_and_proposals_taken_on_the_pages()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner, "mark@example.org", "Mark Member");
        var today = DateOnly.FromDateTime(portal.Clock.GetUtcNow().UtcDateTime);
        var id = await portal.Schedules.CreateAsync(owner.Id, today.AddDays(5), "Advent", cancellationToken: Ct);
        var song = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Joy to the World", Lyrics = "Joy" }, Ct);
        await portal.Roles.AddAsync(owner.Id, id, "Sound", member.Id, null, Ct);
        await portal.Proposals.ProposeAsync(member.Id, id, song, "To open with", Ct);

        // The member says no on the dashboard, and notes a day away.
        using (var marks = Context(portal, member))
        {
            IRenderedComponent<IComponent> home = marks.Render<Home>();
            home.WaitForAssertion(() => Button(home, "I cannot").Click());
            home.WaitForAssertion(() => Assert.Contains("You cannot", home.Markup, StringComparison.Ordinal));
            home.Find("#away-from").Change(today.AddDays(5).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            home.Find("#away-reason").Change("Holiday");
            home.Find("#away-add").Click();
            home.WaitForAssertion(() => Assert.Contains("Holiday", home.Find("#away-list").TextContent, StringComparison.Ordinal));
        }

        // The planner sees who cannot, that the member is away (not why), and the proposal.
        using var context = Context(portal, owner);
        IRenderedComponent<IComponent> dashboard = context.Render<Home>();
        dashboard.WaitForAssertion(() => Assert.Contains("Sound: Mark Member", dashboard.Find("#declined-tasks").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("Holiday", dashboard.Markup, StringComparison.Ordinal);

        IRenderedComponent<IComponent> page = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
        page.WaitForAssertion(() => Assert.Contains("Proposed by Mark Member", page.Find("#proposals").TextContent, StringComparison.Ordinal));
        Assert.Contains("To open with", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Cannot", page.Find(".role-list").TextContent, StringComparison.Ordinal);
        Assert.Contains("Away that day", page.Find(".role-list").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Holiday", page.Markup, StringComparison.Ordinal);

        // Adding the proposed song needs the schedule in editing; then it is in the schedule and the proposal is gone.
        Assert.Empty(page.FindAll("#proposals [aria-label='Add Joy to the World']"));
        Retry(page, () => Button(page, "Edit").Click());
        Retry(page, () => page.Find("#proposals [aria-label='Add Joy to the World']").Click());
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("#proposals")));
        page.WaitForAssertion(() => Assert.Contains("Joy to the World", page.Markup, StringComparison.Ordinal));
        Assert.Empty(await portal.Proposals.ListAsync(owner.Id, id, Ct));
    }

    [Fact]
    public async Task A_new_owner_sees_the_getting_started_list_until_hiding_it()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        using var context = Context(portal, owner);
        IRenderedComponent<IComponent> home = context.Render<Home>();
        home.WaitForAssertion(() => Assert.Contains("Getting started", home.Markup, StringComparison.Ordinal));
        Assert.Equal(["/organisation#members-heading", "/library", "/organisation#apps-heading", "/schedules?new=true"],
            home.FindAll(".setup-steps a").Select(a => a.GetAttribute("href")));
        Assert.Contains(context.JSInterop.Invocations, i => i.Identifier == "localStorage.getItem");

        Button(home, "Hide this list").Click();
        home.WaitForAssertion(() => Assert.DoesNotContain("Getting started", home.Markup, StringComparison.Ordinal));
        Assert.Contains(context.JSInterop.Invocations, i => i.Identifier == "localStorage.setItem" && (string?)i.Arguments[1] == "1");

        // The steps for linking the app are spelled out on the Organisation page.
        IRenderedComponent<IComponent> organisation = context.Render<Components.Pages.Organisation>();
        organisation.WaitForAssertion(() => Assert.Contains("In Cantibeam, choose Tools &gt; Portal...", organisation.Markup, StringComparison.Ordinal));
        Assert.NotEmpty(organisation.Find(".link-steps code.address").TextContent);
    }

    [Fact]
    public void Icons_are_hidden_from_screen_readers_and_known_by_name()
    {
        using var context = new BunitContext();
        foreach (var name in new[] { "up", "down", "remove", "edit", "move" })
        {
            var icon = context.Render<Components.Ui.Icon>(p => p.Add(i => i.Name, name));
            Assert.Equal("true", icon.Find("svg").GetAttribute("aria-hidden"));
            Assert.NotEmpty(icon.Find("path").GetAttribute("d")!);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => context.Render<Components.Ui.Icon>(p => p.Add(i => i.Name, "nope")));
    }

    [Fact]
    public async Task Editing_a_schedule()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Joy to the World", Ccli = "12345", Lyrics = "Verse 1\nJoy to the world, the Lord is come\nLet earth receive her King" }, Ct);
        await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Joyful, joyful" }, Ct);
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Bible, "Test.xml", new MemoryStream(System.Text.Encoding.UTF8.GetBytes(TestBibles.Xml)), Ct);
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 20), "Christmas", cancellationToken: Ct);
        using var context = Context(portal, owner);
        IRenderedComponent<IComponent> page = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
        void Act(Action action) => Retry(page, action);
        page.WaitForAssertion(() => Assert.Equal("Christmas", page.Find("h1").TextContent));
        Assert.Contains("This schedule is empty.", page.Markup, StringComparison.Ordinal);

        Act(() => Button(page, "Edit").Click());
        page.WaitForAssertion(() => Assert.NotNull(page.Find("#text-title")));
        Act(() => page.Find("#date").Change("2026-12-24"));
        Act(() => page.Find("#title").Change("Christmas Eve"));

        Act(() => page.Find("#text-title").Change("Welcome"));
        Act(() => page.Find("#text-body").Change("Merry Christmas"));
        Act(() => PanelButton(page, "#text-body").Click());
        page.WaitForAssertion(() => Assert.Contains("Welcome was added.", page.Markup, StringComparison.Ordinal));
        Act(() => PanelButton(page, "#text-body").Click());
        page.WaitForAssertion(() => Assert.Contains("Enter a title.", page.Markup, StringComparison.Ordinal));

        // A ready-made text fills in the title and text.
        Act(() => page.Find("#text-ready").Change("1"));
        page.WaitForAssertion(() => Assert.Equal("Collection", page.Find("#text-title").GetAttribute("value")));
        Assert.Equal("Collection\nThank you for your gift.", page.Find("#text-body").GetAttribute("value"));
        Act(() => page.Find("#text-ready").Change(""));
        Assert.Equal("Collection", page.Find("#text-title").GetAttribute("value"));
        Act(() => page.Find("#text-title").Change(""));
        Act(() => page.Find("#text-body").Change(""));

        // Results follow the typing, without Search or Enter.
        Act(() => page.Find("#song-query").Input("Joy"));
        page.WaitForAssertion(() => Assert.Contains("2 songs found.", page.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(5));

        // A quick look at the lyrics before adding: shown under the song, hidden again with the same button.
        page.WaitForAssertion(() => Labelled(page, "Preview Joy to the World").Click());
        page.WaitForAssertion(() => Assert.Contains("Let earth receive her King", page.Markup, StringComparison.Ordinal));
        Assert.Contains("CCLI 12345", page.Markup, StringComparison.Ordinal);
        Assert.Equal("true", Labelled(page, "Preview Joy to the World").GetAttribute("aria-expanded"));
        Act(() => Labelled(page, "Preview Joyful, joyful").Click());
        page.WaitForAssertion(() => Assert.Contains("This song has no lyrics yet.", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Let earth receive her King", page.Markup, StringComparison.Ordinal);
        Act(() => Labelled(page, "Preview Joyful, joyful").Click());
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".song-preview")));

        page.WaitForAssertion(() => Labelled(page, "Add Joy to the World").Click());
        page.WaitForAssertion(() => Assert.Contains("Joy to the World was added.", page.Markup, StringComparison.Ordinal));

        // A song that is not in the library: the new-song form opens on request with the searched title, and adds it to both.
        Assert.Null(page.Find("details.new-song").GetAttribute("open"));
        Act(() => page.Find("#song-query").Input("O Holy Night"));
        page.Find("form[role=search]").Submit(); // Enter searches at once.
        page.WaitForAssertion(() => Assert.Contains("No songs found.", page.Markup, StringComparison.Ordinal));
        Assert.Null(page.Find("details.new-song").GetAttribute("open")); // A typo does not become a new song by itself.
        Act(() => page.Find("#add-as-new").Click());
        Assert.NotNull(page.Find("details.new-song").GetAttribute("open"));
        Assert.Equal("O Holy Night", page.Find("#new-song-title").GetAttribute("value"));
        Act(() => page.Find("#new-song-author").Change("Adolphe Adam"));
        Act(() => page.Find("#new-song-lyrics").Change("O holy night, the stars are brightly shining"));
        Act(() => Button(page, "Add to the library and the schedule").Click());
        page.WaitForAssertion(() => Assert.Contains("O Holy Night was added to the library and the schedule.", page.Markup, StringComparison.Ordinal));
        Assert.Equal(string.Empty, page.Find("#new-song-title").GetAttribute("value"));
        Assert.Equal("Adolphe Adam", Assert.Single(await portal.Songs.SearchAsync(owner.Id, "Holy", Ct)).Author);
        Act(() => Button(page, "Add to the library and the schedule").Click());
        page.WaitForAssertion(() => Assert.Contains("Enter the title of the song.", page.Markup, StringComparison.Ordinal));

        // A misspelt song that is in the library: offered before a duplicate is saved.
        Act(() => page.Find("#song-query").Input("Joy to the Wrld"));
        page.Find("form[role=search]").Submit();
        page.WaitForAssertion(() => Assert.Contains("No songs found.", page.Markup, StringComparison.Ordinal));
        Act(() => page.Find("#add-as-new").Click());
        Act(() => Button(page, "Add to the library and the schedule").Click());
        page.WaitForAssertion(() => Assert.Contains("These songs in the library look the same.", page.Markup, StringComparison.Ordinal));
        Act(() => Labelled(page, "Add Joy to the World").Click());
        page.WaitForAssertion(() => Assert.Contains("Joy to the World was added.", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("These songs in the library look the same.", page.Markup, StringComparison.Ordinal);
        Assert.Empty(await portal.Songs.SearchAsync(owner.Id, "Wrld", Ct));

        // Or added anyway, when it really is another song.
        Act(() => page.Find("#song-query").Input("Silent Nite"));
        page.Find("form[role=search]").Submit();
        page.WaitForAssertion(() => Assert.Contains("No songs found.", page.Markup, StringComparison.Ordinal));
        Act(() => page.Find("#add-as-new").Click());
        Act(() => page.Find("#new-song-lyrics").Change("[Verse 1]\nO holy night, the stars are brightly shining"));
        Act(() => Button(page, "Add to the library and the schedule").Click());
        page.WaitForAssertion(() => Assert.Contains("These songs in the library look the same.", page.Markup, StringComparison.Ordinal));
        Act(() => Button(page, "Add mine anyway").Click());
        page.WaitForAssertion(() => Assert.Contains("Silent Nite was added to the library and the schedule.", page.Markup, StringComparison.Ordinal));

        // A Bible passage from the library's only Bible.
        Assert.Contains("From Test.", page.Markup, StringComparison.Ordinal);
        Act(() => page.Find("#passage-reference").Change("John 3:16-17"));
        Act(() => PanelButton(page, "#passage-reference").Click());
        page.WaitForAssertion(() => Assert.Matches("John 3:16.?17 .* was added\\.", page.Markup));
        Assert.Equal(string.Empty, page.Find("#passage-reference").GetAttribute("value"));

        // Emptying the search field clears the results.
        Act(() => page.Find("#song-query").Input(string.Empty));
        page.WaitForAssertion(() => Assert.DoesNotContain("No songs found.", page.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(5));

        Act(() => page.Find("#countdown-minutes").Change("10"));
        Act(() => PanelButton(page, "#countdown-minutes").Click());
        page.WaitForAssertion(() => Assert.Contains("The countdown was added.", page.Markup, StringComparison.Ordinal));
        Act(() => page.Find("#countdown-minutes").Change("0"));
        Act(() => PanelButton(page, "#countdown-minutes").Click());
        page.WaitForAssertion(() => Assert.Contains("Choose between 1 and 600 minutes.", page.Markup, StringComparison.Ordinal));

        // The error shows in the panel that caused it, not at the top; the next add there clears it.
        var countdownPanel = page.FindAll("details.panel").Single(p => p.QuerySelector("#countdown-minutes") is not null);
        Assert.Contains("Choose between 1 and 600 minutes.", countdownPanel.TextContent, StringComparison.Ordinal);
        Assert.Single(page.FindAll(".alert-error"));

        // After an add, a short toast confirms it where a phone user looks, and goes away by itself.
        Act(() => page.Find("#countdown-minutes").Change("10"));
        Act(() => PanelButton(page, "#countdown-minutes").Click());
        page.WaitForAssertion(() => Assert.Equal("The countdown was added.", page.Find(".toast").TextContent));
        Assert.Empty(page.FindAll(".alert-error"));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".toast")), TimeSpan.FromSeconds(10));
        Act(() => Labelled(page, "Remove Countdown").Click());

        // While editing, a bar with Done and Undo stays at the bottom of the page (shown on narrow screens).
        Assert.Contains("Done", page.Find(".edit-bar").TextContent, StringComparison.Ordinal);

        // An announcement is changed where it is.
        Act(() => Labelled(page, "Change Welcome").Click());
        page.WaitForAssertion(() => Assert.Equal("Merry Christmas", page.Find("#edit-text").GetAttribute("value")));
        Act(() => page.Find("#edit-text").Change("Merry Christmas and welcome"));
        Act(() => Button(page, "Apply").Click());
        page.WaitForAssertion(() => Assert.Contains("Welcome was changed.", page.Markup, StringComparison.Ordinal));
        Assert.Empty(page.FindAll("#edit-text"));
        Assert.Contains("Merry Christmas and welcome", page.Markup, StringComparison.Ordinal);
        Act(() => Labelled(page, "Change Countdown").Click());
        page.WaitForAssertion(() => Assert.Equal("10", page.Find("#edit-minutes").GetAttribute("value")));
        Act(() => page.Find(".item-edit").QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Cancel").Click());
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("#edit-minutes")));

        // New items can go after a chosen item instead of at the end.
        var afterFirst = page.FindAll("#insert-after option").First(o => o.TextContent.StartsWith("After 1.", StringComparison.Ordinal));
        Act(() => page.Find("#insert-after").Change(afterFirst.GetAttribute("value")));
        Act(() => page.Find("#countdown-minutes").Change("3"));
        Act(() => PanelButton(page, "#countdown-minutes").Click());
        page.WaitForAssertion(() => Assert.Contains(page.FindAll("ol.item-list .item-kind"), k => k.TextContent.Trim() == "2. Countdown"));
        Act(() => page.Find("#insert-after").Change(string.Empty));
        Act(() => Labelled(page, "Remove Countdown").Click()); // The first one, in place 2.
        page.WaitForAssertion(() => Assert.DoesNotContain(page.FindAll("ol.item-list .item-kind"), k => k.TextContent.Trim() == "2. Countdown"));

        // Files go up as plain HTTP requests from the page's script (see WebUploadTests); here the page's side.
        var upload = page.FindComponent<FileUpload>();
        Act(() => page.Find("#file").Change(string.Empty));
        var call = Assert.Single(context.JSInterop.Invocations, i => i.Identifier == "cantibeam.upload");
        Assert.Equal("/upload/schedule/" + id, call.Arguments[1]);
        Assert.Equal("test-token", call.Arguments[2]);
        Assert.Equal(1024L * 1024, call.Arguments[3]);
        await upload.Instance.Progress("star.png", 40);
        page.WaitForAssertion(() => Assert.Contains("Uploading star.png: 40 %", page.Markup, StringComparison.Ordinal));
        Assert.True(upload.Instance.IsUploading);
        Assert.NotNull(page.Find("#file").GetAttribute("disabled"));
        var (path, name) = ScheduleService.FileOf(await portal.Schedules.AddFileAsync(owner.Id, id, new MemoryStream([1, 2, 3]), "star.png", "image/png", Ct));
        await upload.Instance.Uploaded("star.png", System.Text.Json.JsonSerializer.Serialize(new UploadedItem(path, name), System.Text.Json.JsonSerializerOptions.Web));
        page.WaitForAssertion(() => Assert.Contains("star.png was added.", page.Markup, StringComparison.Ordinal));
        await upload.Instance.Failed("huge.png", 413, string.Empty);
        page.WaitForAssertion(() => Assert.Contains("huge.png is too large", page.Markup, StringComparison.Ordinal));
        await upload.Instance.Failed("notes.txt", 400, "{\"error\":\"Cantibeam cannot show this kind of file.\"}");
        page.WaitForAssertion(() => Assert.Contains("cannot show this kind of file", page.Markup, StringComparison.Ordinal));
        await upload.Instance.Done();
        page.WaitForAssertion(() => Assert.Null(page.Find("#file").GetAttribute("disabled")));
        Assert.False(upload.Instance.IsUploading);
        Assert.Contains("/download/schedule/" + id + "/file/", page.Markup, StringComparison.Ordinal);

        Act(() => Labelled(page, "Move Joy to the World up").Click());
        page.WaitForAssertion(() => Assert.Contains("Joy to the World moved up to place 1.", page.Markup, StringComparison.Ordinal));

        // At the top, the keyboard stays on the item that moved, on its other arrow.
        string Focused() => (string)context.JSInterop.Invocations.Last(i => i.Identifier == "cantibeam.focus").Arguments[0]!;
        page.WaitForAssertion(() => Assert.StartsWith("down-", Focused(), StringComparison.Ordinal));
        Assert.NotNull(page.Find("#" + Focused()));
        Act(() => Labelled(page, "Move Joy to the World down").Click());
        page.WaitForAssertion(() => Assert.Contains("moved down to place 2.", page.Markup, StringComparison.Ordinal));
        // Long moves: "Move to" a chosen place, or dragging with a mouse.
        Act(() => Labelled(page, "Move Joy to the World to another place").Click());
        page.WaitForAssertion(() => Assert.Equal("2", page.Find("#move-place").GetAttribute("value")));
        Assert.Contains("2 (now)", page.Find("#move-place").TextContent, StringComparison.Ordinal);
        Act(() => page.Find("#move-place").Change("4"));
        Act(() => page.Find(".item-edit").QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Move").Click());
        page.WaitForAssertion(() => Assert.Contains("Joy to the World moved down to place 4.", page.Markup, StringComparison.Ordinal));
        page.WaitForAssertion(() => Assert.StartsWith("moveto-", Focused(), StringComparison.Ordinal));
        var rows = page.FindAll("ol.item-list > li.item");
        rows[3].DragStart();
        Act(() => page.FindAll("ol.item-list > li.item")[1].Drop());
        page.WaitForAssertion(() => Assert.Contains("Joy to the World moved up to place 2.", page.Markup, StringComparison.Ordinal));
        Act(() => Labelled(page, "Remove star.png").Click());
        page.WaitForAssertion(() => Assert.Contains("star.png was removed.", page.Markup, StringComparison.Ordinal));
        page.WaitForAssertion(() => Assert.StartsWith("remove-", Focused(), StringComparison.Ordinal));

        // A removed item can be put back, in its place.
        Act(() => Button(page, "Undo").Click());
        page.WaitForAssertion(() => Assert.Contains("star.png is back.", page.Markup, StringComparison.Ordinal));
        Assert.Empty(page.FindAll("#undo-remove"));
        Act(() => Labelled(page, "Remove star.png").Click());
        page.WaitForAssertion(() => Assert.NotNull(page.Find("#undo-remove")));
        Assert.Contains("Not saved yet", page.Markup, StringComparison.Ordinal);

        // The changes are saved a moment after the editing pauses, while the page keeps editing.
        page.WaitForAssertion(() => Assert.Contains("All changes saved at", page.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        var saved = await portal.Schedules.GetAsync(owner.Id, id, Ct);
        Assert.Equal(("Christmas Eve", new DateOnly(2026, 12, 24), 7), (saved.Title, saved.Date, saved.Items.Count));
        Assert.NotNull(page.Find("#text-title"));

        Act(() => Button(page, "Done").Click());
        page.WaitForAssertion(() => Assert.Contains("The schedule was saved.", page.Markup, StringComparison.Ordinal));
        Assert.Equal(7, (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Items.Count);

        Assert.Contains("Draft: the Cantibeam computers of your church do not pick it up yet.", page.Markup, StringComparison.Ordinal);
        Act(() => Button(page, "Mark as ready").Click());
        page.WaitForAssertion(() => Assert.NotNull(page.FindAll("button").FirstOrDefault(b => b.TextContent.Trim() == "Back to draft")));
        Assert.Contains("Ready: the Cantibeam computers of your church pick it up.", page.Markup, StringComparison.Ordinal);
        Assert.Contains("The schedule is ready: the church computers can pick it up.", page.Markup, StringComparison.Ordinal);
        Act(() => Button(page, "Back to draft").Click());
        page.WaitForAssertion(() => Assert.NotNull(page.FindAll("button").FirstOrDefault(b => b.TextContent.Trim() == "Mark as ready")));

        // Editing a ready schedule asks first, because it goes back to draft; saying no leaves it ready.
        Act(() => Button(page, "Mark as ready").Click());
        page.WaitForAssertion(() => Assert.NotNull(page.FindAll("button").FirstOrDefault(b => b.TextContent.Trim() == "Back to draft")));
        Act(() => Button(page, "Edit").Click());
        page.WaitForAssertion(() => Assert.NotNull(page.Find("#reopen")));
        Assert.DoesNotContain(page.FindAll("button"), b => b.TextContent.Trim() == "Done");
        Act(() => Button(page, "Cancel").Click());
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("#reopen")));
        Assert.Equal(ScheduleStatus.Final, (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Status);
        Act(() => Button(page, "Edit").Click());
        page.WaitForAssertion(() => Assert.NotNull(page.Find("#reopen")));
        Act(() => Button(page, "Yes, back to draft and edit").Click());
        page.WaitForAssertion(() => Assert.NotNull(page.FindAll("button").FirstOrDefault(b => b.TextContent.Trim() == "Done")));
        Assert.Equal(ScheduleStatus.Draft, (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Status);
        Act(() => Button(page, "Done").Click());
        page.WaitForAssertion(() => Assert.NotNull(page.FindAll("button").FirstOrDefault(b => b.TextContent.Trim() == "Mark as ready")));

        // Undo puts back the schedule as it was when editing started, also after the changes were saved.
        Act(() => Button(page, "Edit").Click());
        page.WaitForAssertion(() => page.Find("#title").Change("Christmas Night"));
        page.WaitForAssertion(() => Assert.Contains("All changes saved at", page.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        Assert.Equal("Christmas Night", (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Title);
        Act(() => Button(page, "Undo my changes").Click());
        page.WaitForAssertion(() => Assert.Contains("Your changes were undone.", page.Markup, StringComparison.Ordinal));
        Assert.Equal("Christmas Eve", (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Title);

        // Closing the page while editing saves the last change and gives the lock back.
        Act(() => Button(page, "Edit").Click());
        page.WaitForAssertion(() => page.Find("#title").Change("Holy Night"));
        context.Dispose();
        var member = await portal.AddMemberAsync(owner);
        // The page lets go of the lock in the background as it closes.
        var acquired = false;
        for (var i = 0; i < 50 && !acquired; i++)
        {
            acquired = (await portal.Schedules.AcquireLockAsync(member.Id, id, Ct)).Acquired;
            if (!acquired)
            {
                await Task.Delay(20, Ct);
            }
        }

        Assert.True(acquired);
        Assert.Equal("Holy Night", (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Title);
    }

    [Fact]
    public async Task Templates_are_saved_from_a_schedule_and_used_for_new_ones()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 11, 29), "Advent", cancellationToken: Ct);
        await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct);
        var version = (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Version;
        await portal.Schedules.SaveAsync(owner.Id, id, version, new DateOnly(2026, 11, 29), "Advent", ScheduleStatus.Draft, [new Cantibeam.Core.Schedules.TextItem("Welcome", "Good morning")], Ct);
        await portal.Schedules.ReleaseLockAsync(owner.Id, id, Ct);
        using var context = Context(portal, owner);

        IRenderedComponent<IComponent> schedule = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
        schedule.WaitForAssertion(() => Assert.Equal("Advent", schedule.Find("#template-name").GetAttribute("placeholder")));
        schedule.Find(".save-template-form").Submit(); // No name typed: named after the schedule.
        schedule.WaitForAssertion(() => Assert.Contains("The template Advent was saved.", schedule.Markup, StringComparison.Ordinal));

        IRenderedComponent<IComponent> page = context.Render<Schedules>();
        page.WaitForAssertion(() => Assert.Contains("Templates (1)", page.Markup, StringComparison.Ordinal));
        var template = Assert.Single(await portal.Schedules.ListTemplatesAsync(owner.Id, Ct));
        Assert.Contains(page.FindAll("#start-with option"), o => o.GetAttribute("value") == "copy:" + id);
        Assert.NotNull(page.Find("#new-title").GetAttribute("required"));
        page.Find("#start-with").Change("template:" + template.Id);
        Assert.Null(page.Find("#new-title").GetAttribute("required")); // The template's name will do.
        page.Find("form").Submit();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        page.WaitForAssertion(() => Assert.EndsWith("?edit=true", navigation.Uri, StringComparison.Ordinal));
        Assert.Equal(2, (await portal.Schedules.ListAsync(owner.Id, null, null, Ct)).Count(s => s.Title == "Advent"));

        Labelled(page, "Delete the template Advent?").Click();
        Button(page, "Yes").Click();
        page.WaitForAssertion(() => Assert.Contains("The template Advent was deleted.", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Templates (", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Notes_on_a_schedule_are_written_and_deleted_on_its_page()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var id = await portal.Schedules.CreateAsync(member.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        portal.Mail.Sent.Clear();
        using var context = Context(portal, owner);
        IRenderedComponent<IComponent> page = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
        page.WaitForAssertion(() => Assert.Contains("No notes on this schedule yet.", page.Markup, StringComparison.Ordinal));

        Button(page, "Add note").Click();
        page.WaitForAssertion(() => Assert.Contains("Write something in the note.", page.Find("#comments-heading").ParentElement!.TextContent, StringComparison.Ordinal));
        page.Find("#comment-text").Change("Who brings the candles?");
        Button(page, "Add note").Click();
        page.WaitForAssertion(() => Assert.Contains("Who brings the candles?", page.Find("ol.comment-list").TextContent, StringComparison.Ordinal));
        Assert.Equal(string.Empty, page.Find("#comment-text").GetAttribute("value"));
        var mailed = Assert.Single(portal.Mail.Sent); // To the member who made the schedule.
        Assert.Equal("member@example.org", mailed.To);
        Assert.EndsWith("/schedules/" + id, mailed.Link!.ToString(), StringComparison.Ordinal);

        Labelled(page, "Delete this note?").Click();
        Button(page, "Yes").Click();
        page.WaitForAssertion(() => Assert.Contains("No notes on this schedule yet.", page.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_order_of_service_is_added_on_the_schedule_and_left_out_of_the_shared_page()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 20), "Advent", cancellationToken: Ct);
        await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct);
        await portal.Schedules.SaveAsync(owner.Id, id, (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Version, new DateOnly(2026, 12, 20), "Advent",
            ScheduleStatus.Draft, [new TextItem("Welcome", "Good morning"), new OverviewItem("Today's service")], Ct);
        await portal.Schedules.ReleaseLockAsync(owner.Id, id, Ct);
        using var context = Context(portal, owner);

        var link = await portal.Sharing.ShareAsync(owner.Id, id, Ct);
        IRenderedComponent<IComponent> shared = context.Render<Share>(p => p.Add(x => x.Id, id).Add(x => x.Token, link.Split('/')[2]));
        shared.WaitForAssertion(() => Assert.Contains("Good morning", shared.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Today&#x27;s service", shared.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Today's service", shared.Markup, StringComparison.Ordinal);

        IRenderedComponent<IComponent> page = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
        void Act(Action action) => Retry(page, action);
        page.WaitForAssertion(() => Assert.Contains("Welcome", page.Markup, StringComparison.Ordinal));
        Act(() => Button(page, "Edit").Click());
        Act(() => page.Find("#add-overview").Click());
        page.WaitForAssertion(() => Assert.Contains("The order of service was added.", page.Markup, StringComparison.Ordinal));
        Assert.Equal(3, page.FindAll("[id^='remove-']").Count);
    }

    [Fact]
    public async Task Verses_to_sing_are_chosen_on_the_schedule_and_shown_on_the_shared_page()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var psalm = new Song { Title = "Psalm 42", Lyrics = "Verse 1\nFirst stanza\n\nVerse 2\nSecond stanza\n\nVerse 3\nThird stanza" };
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 20), "Advent", cancellationToken: Ct);
        await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct);
        await portal.Schedules.SaveAsync(owner.Id, id, (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Version, new DateOnly(2026, 12, 20), "Advent",
            ScheduleStatus.Draft, [new SongItem(psalm) { Verses = "1, 3" }], Ct);
        await portal.Schedules.ReleaseLockAsync(owner.Id, id, Ct);
        using var context = Context(portal, owner);

        var link = await portal.Sharing.ShareAsync(owner.Id, id, Ct);
        IRenderedComponent<IComponent> shared = context.Render<Share>(p => p.Add(x => x.Id, id).Add(x => x.Token, link.Split('/')[2]));
        shared.WaitForAssertion(() => Assert.Contains("Psalm 42: 1, 3", shared.Markup, StringComparison.Ordinal));
        Assert.Contains("Third stanza", shared.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Second stanza", shared.Markup, StringComparison.Ordinal);

        IRenderedComponent<IComponent> page = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
        void Act(Action action) => Retry(page, action);
        page.WaitForAssertion(() => Assert.Contains("Psalm 42: 1, 3", page.Markup, StringComparison.Ordinal));
        Act(() => Button(page, "Edit").Click());
        Act(() => page.FindAll("[id^='edit-']").First(e => e.TagName == "BUTTON").Click());
        page.WaitForAssertion(() => Assert.Equal("1, 3", page.Find("#edit-title").GetAttribute("value")));
        Assert.Contains("This song has verses 1, 2, 3.", page.Find("#verses-hint").TextContent, StringComparison.Ordinal);

        Act(() => page.Find("#edit-title").Change("the first"));
        Act(() => Button(page, "Apply").Click());
        page.WaitForAssertion(() => Assert.Contains("Write the verses as numbers, such as 1, 3, 5 or 1-3.", page.Markup, StringComparison.Ordinal));
        Act(() => page.Find("#edit-title").Change("2"));
        Act(() => Button(page, "Apply").Click());
        page.WaitForAssertion(() => Assert.Contains("Psalm 42: 2", page.Markup, StringComparison.Ordinal));

        // The lyrics are changed in the same form; Done applies a form that is still open.
        Act(() => page.FindAll("[id^='edit-']").First(e => e.TagName == "BUTTON").Click());
        page.WaitForAssertion(() => Assert.Contains("Second stanza", page.Find("#edit-lyrics").GetAttribute("value"), StringComparison.Ordinal));
        Assert.Empty(page.FindAll("#edit-in-library")); // This song is not in the library.
        Act(() => page.Find("#edit-lyrics").Change("Verse 2\nChanged stanza"));
        Act(() => Button(page, "Done").Click());
        page.WaitForAssertion(() => Assert.Contains("The schedule was saved.", page.Markup, StringComparison.Ordinal));
        var saved = Assert.IsType<SongItem>(Assert.Single((await portal.Schedules.GetAsync(owner.Id, id, Ct)).Items));
        Assert.Equal("Verse 2\nChanged stanza", saved.Song.Lyrics);
    }

    [Fact]
    public async Task Done_applies_an_open_form_of_any_item_and_formatting_tags_are_not_shown()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 20), "Advent", cancellationToken: Ct);
        await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct);
        await portal.Schedules.SaveAsync(owner.Id, id, (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Version, new DateOnly(2026, 12, 20), "Advent",
            ScheduleStatus.Draft, [new TextItem("Welcome", "Good {b}morning{/b}"), new SongItem(new Song { Title = "Holy", Lyrics = "{color:red}Holy{/color} holy {softly}" })], Ct);
        await portal.Schedules.ReleaseLockAsync(owner.Id, id, Ct);
        using var context = Context(portal, owner);

        var link = await portal.Sharing.ShareAsync(owner.Id, id, Ct);
        IRenderedComponent<IComponent> shared = context.Render<Share>(p => p.Add(x => x.Id, id).Add(x => x.Token, link.Split('/')[2]));
        shared.WaitForAssertion(() => Assert.Contains("Good morning", shared.Markup, StringComparison.Ordinal));
        Assert.Equal("Holy holy", shared.Find(".lyric-line").TextContent.Trim());

        async Task<string> EditAsync(string? text)
        {
            IRenderedComponent<IComponent> page = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
            void Act(Action action) => Retry(page, action);
            page.WaitForAssertion(() => Assert.Contains("Welcome", page.Markup, StringComparison.Ordinal));
            Act(() => Button(page, "Edit").Click());
            Act(() => page.FindAll("[id^='edit-']").First(e => e.TagName == "BUTTON").Click());
            page.WaitForAssertion(() => Assert.Equal("Welcome", page.Find("#edit-title").GetAttribute("value")));
            if (text is not null)
            {
                Act(() => page.Find("#edit-title").Change(text));
            }

            Act(() => Button(page, "Done").Click());
            page.WaitForAssertion(() => Assert.NotNull(Button(page, "Edit")));
            return (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Items[0].Title;
        }

        var version = (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Version;
        Assert.Equal("Welcome", await EditAsync(null));
        Assert.Equal(version + 1, (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Version); // Opened to edit, not saved.
        Assert.Equal("Hello", await EditAsync("Hello"));
    }

    [Fact]
    public async Task Tasks_are_given_on_the_schedule_and_shown_on_the_overview()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var today = DateOnly.FromDateTime(portal.Clock.GetUtcNow().UtcDateTime);
        var id = await portal.Schedules.CreateAsync(owner.Id, today.AddDays(4), "Advent", cancellationToken: Ct);
        using var context = Context(portal, owner);

        IRenderedComponent<IComponent> page = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
        page.WaitForAssertion(() => Assert.Contains("No tasks given yet.", page.Markup, StringComparison.Ordinal));
        Assert.Contains(page.FindAll("#role-suggestions option"), o => o.GetAttribute("value") == "Worship leader");

        // A member.
        page.Find("#role-task").Change("Worship leader");
        page.Find("#role-person").Change(owner.Id.ToString());
        Button(page, "Add task").Click();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".role-list li")));
        Assert.Contains("Olivia Owner (you)", page.Find(".role-list").TextContent, StringComparison.Ordinal);

        // Someone without an account; without a name it says what is missing.
        page.Find("#role-task").Change("Reader");
        page.Find("#role-person").Change("other");
        Button(page, "Add task").Click();
        page.WaitForAssertion(() => Assert.Contains("Choose a member, or enter the name of who does it.", page.Markup, StringComparison.Ordinal));
        page.Find("#role-name").Change("Grandma Jo");
        Button(page, "Add task").Click();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".role-list li").Count));
        Assert.Empty(page.FindAll("#role-name"));

        page.Find("[aria-label='Remove Reader: Grandma Jo']").Click();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".role-list li")));

        // A proposed roster for the next service: the tasks of this one, for whoever did them. Nothing is added by asking.
        var mark = await portal.AddMemberAsync(owner, "mark@example.org", "Mark Member");
        await portal.Roles.AddAsync(owner.Id, id, "Sound", mark.Id, null, Ct);
        var nextId = await portal.Schedules.CreateAsync(owner.Id, today.AddDays(11), "Christmas", cancellationToken: Ct);
        IRenderedComponent<IComponent> next = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, nextId));
        next.WaitForAssertion(() => Assert.NotNull(next.Find("#roster-propose")));
        Assert.Empty(next.FindAll("#roster"));
        next.Find("#roster-propose").Click();
        next.WaitForAssertion(() => Assert.Equal(2, next.FindAll("#roster li").Count));
        Assert.Contains("Mark Member", next.Find("#roster").TextContent, StringComparison.Ordinal);
        Assert.Empty(await portal.Roles.ListAsync(owner.Id, nextId, Ct));
        next.Find("[aria-label='Add Sound: Mark Member']").Click();
        next.WaitForAssertion(() => Assert.Single(next.FindAll("#roster li")));
        Assert.Equal("Sound", Assert.Single(await portal.Roles.ListAsync(owner.Id, nextId, Ct)).Role);
        next.Find("#roster-close").Click();
        next.WaitForAssertion(() => Assert.Empty(next.FindAll("#roster")));

        // With every task given there is nothing left to propose, and the page says so.
        await portal.Roles.AddAsync(owner.Id, nextId, "Worship leader", owner.Id, null, Ct);
        next.Find("#roster-propose").Click();
        next.WaitForAssertion(() => Assert.Contains("Nothing to propose", next.Find("#roster").TextContent, StringComparison.Ordinal));

        IRenderedComponent<IComponent> home = context.Render<Home>();
        home.WaitForAssertion(() => Assert.Contains("My next tasks", home.Markup, StringComparison.Ordinal));
        Assert.Contains("Worship leader", home.Find("#tasks-heading").ParentElement!.TextContent, StringComparison.Ordinal);
        Assert.Equal($"/schedules/{id}", home.Find("#tasks-heading").ParentElement!.QuerySelector("a")!.GetAttribute("href"));
    }

    [Fact]
    public async Task A_schedule_is_shared_and_the_calendar_turned_on_from_the_pages()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        using var context = Context(portal, owner);

        IRenderedComponent<IComponent> schedule = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
        schedule.WaitForAssertion(() => Assert.NotNull(Button(schedule, "Make a share link")));
        Button(schedule, "Make a share link").Click();
        schedule.WaitForAssertion(() => Assert.Contains($"/share/{id}/", schedule.Find("#share-link").GetAttribute("value"), StringComparison.Ordinal));
        var first = schedule.Find("#share-link").GetAttribute("value");
        Button(schedule, "New link").Click();
        schedule.WaitForAssertion(() => Assert.NotEqual(first, schedule.Find("#share-link").GetAttribute("value")));
        Button(schedule, "Stop sharing").Click();
        schedule.WaitForAssertion(() => Assert.Contains("The schedule is no longer shared.", schedule.Markup, StringComparison.Ordinal));
        Assert.Empty(schedule.FindAll("#share-link"));

        // The shared page itself, as a reader without an account sees it.
        var link = await portal.Sharing.ShareAsync(owner.Id, id, Ct);
        IRenderedComponent<IComponent> shared = context.Render<Share>(p => p.Add(x => x.Id, id).Add(x => x.Token, link.Split('/')[2]));
        shared.WaitForAssertion(() => Assert.Equal("Advent", shared.Find("h1").TextContent));
        Assert.Contains("This schedule has no items yet.", shared.Markup, StringComparison.Ordinal);
        IRenderedComponent<IComponent> wrong = context.Render<Share>(p => p.Add(x => x.Id, id).Add(x => x.Token, "wrong"));
        wrong.WaitForAssertion(() => Assert.Contains("This link does not work (any more)", wrong.Markup, StringComparison.Ordinal));

        IRenderedComponent<IComponent> organisation = context.Render<Components.Pages.Organisation>();
        organisation.WaitForAssertion(() => Assert.NotNull(organisation.Find("#calendar-heading")));
        organisation.Find("#calendar-heading").ParentElement!.QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Turn on").Click();
        organisation.WaitForAssertion(() => Assert.EndsWith(".ics", organisation.Find("#calendar-link").GetAttribute("value"), StringComparison.Ordinal));

        IRenderedComponent<IComponent> list = context.Render<Schedules>();
        list.WaitForAssertion(() => Assert.Contains("Add the services to your calendar", list.Markup, StringComparison.Ordinal));
        Assert.Equal(organisation.Find("#calendar-link").GetAttribute("value"), list.Find("#calendar-link").GetAttribute("value"));

        organisation.Find("#calendar-heading").ParentElement!.QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Turn off").Click();
        organisation.WaitForAssertion(() => Assert.Contains("The calendar link no longer works.", organisation.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Planning_and_deleting_schedules()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 1, 4), "Last winter", cancellationToken: Ct);
        using var context = Context(portal, owner);
        IRenderedComponent<IComponent> page = context.Render<Schedules>();
        page.WaitForAssertion(() => Assert.Contains("No schedules planned yet.", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain(context.JSInterop.Invocations, i => i.Identifier == "cantibeam.focus");

        // "Plan a schedule" on the overview opens this page with the form ready to type in.
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/schedules?new=true");
        IRenderedComponent<IComponent> planning = context.Render<Schedules>();
        planning.WaitForAssertion(() => Assert.Contains(context.JSInterop.Invocations, i => i.Identifier == "cantibeam.focus" && (string?)i.Arguments[0] == "new-title"));
        Assert.Equal("2026-12-06", planning.Find("#new-date").GetAttribute("value"));

        page.Find("input[type=checkbox]").Change(true);
        page.WaitForAssertion(() => Assert.Contains("Last winter", page.Markup, StringComparison.Ordinal));

        page.Find("#new-date").Change("2026-12-27");
        page.Find("#new-title").Change("After Christmas");
        page.Find("form").Submit();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        page.WaitForAssertion(() => Assert.EndsWith("?edit=true", navigation.Uri, StringComparison.Ordinal));

        // The new schedule opens from that address straight into editing.
        var created = (await portal.Schedules.ListAsync(owner.Id, null, null, Ct)).Single(s => s.Title == "After Christmas");
        IRenderedComponent<IComponent> editor = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, created.Id));
        editor.WaitForAssertion(() => Assert.NotNull(editor.Find("#text-title")));

        Labelled(page, "Delete the schedule Last winter?").Click();
        Button(page, "No").Click();
        Labelled(page, "Delete the schedule Last winter?").Click();
        Button(page, "Yes").Click();
        page.WaitForAssertion(() => Assert.Contains("The schedule was moved to Recently deleted.", page.Markup, StringComparison.Ordinal));
        Assert.Single(await portal.Schedules.ListAsync(owner.Id, null, null, Ct));

        // A deleted schedule can be restored from Recently deleted.
        Assert.Contains("Recently deleted (1)", page.Markup, StringComparison.Ordinal);
        Labelled(page, "Restore Last winter").Click();
        page.WaitForAssertion(() => Assert.Contains("Last winter is back.", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Recently deleted (", page.Markup, StringComparison.Ordinal);
        Assert.Equal(2, (await portal.Schedules.ListAsync(owner.Id, null, null, Ct)).Count);
    }

    [Fact]
    public async Task Writing_a_song()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        using var context = Context(portal, owner);
        IRenderedComponent<IComponent> page = context.Render<SongEdit>();
        page.WaitForAssertion(() => Assert.Equal("New song", page.Find("h1").TextContent));
        Assert.Contains("Automatic translation becomes available", page.Markup, StringComparison.Ordinal);

        page.Find("#title").Change("Silent Night");
        page.Find("#lyrics").Input("Silent night\nholy night\nall is calm\nall is bright");
        Assert.Contains("Slides (1)", page.Markup, StringComparison.Ordinal); // The preview follows the typing.
        Assert.Contains("all is bright", page.Find("ol.slides").TextContent, StringComparison.Ordinal);
        page.Find("#author").Change("Joseph Mohr");
        Button(page, "Save").Click();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        page.WaitForAssertion(() => Assert.Contains("/songs/", navigation.Uri, StringComparison.Ordinal));

        page.Find("#lines").Change("2");
        page.FindAll("button").Last(b => b.TextContent.Trim() == "Reformat").Click();
        page.WaitForAssertion(() => Assert.Contains("The lyrics were reformatted.", page.Markup, StringComparison.Ordinal));
        Assert.Equal(2, page.FindAll("ol.slides > li.slide").Count);

        // The reformatted lyrics are not saved: leaving the page asks first, and stays when the answer is no.
        var songPage = navigation.Uri;
        navigation.NavigateTo("/schedules");
        Assert.Equal(songPage, navigation.Uri);
        Assert.Contains(context.JSInterop.Invocations, i => i.Identifier == "confirm"
            && (string?)i.Arguments[0] == "You have changes that are not saved yet. Leave this page anyway?");

        Assert.Contains(page.FindAll("#languages option"), o => o.GetAttribute("value") == "Nederlands");
        page.Find("#language").Input("Dutch");
        Button(page, "Add a translation").Click();
        page.WaitForAssertion(() => Assert.Contains("Translation: Dutch", page.Markup, StringComparison.Ordinal));
        page.FindAll("textarea.lyrics")[^1].Change("Stille nacht");
        Labelled(page, "Remove the Dutch translation?").Click();
        Button(page, "Yes").Click();
        page.WaitForAssertion(() => Assert.DoesNotContain("Translation: Dutch", page.Markup, StringComparison.Ordinal));

        Labelled(page, "Delete the song Silent Night?").Click();
        Button(page, "Yes").Click();
        page.WaitForAssertion(() => Assert.EndsWith("/songs", navigation.Uri, StringComparison.Ordinal));

        IRenderedComponent<IComponent> list = context.Render<Songs>();
        list.WaitForAssertion(() => Assert.Contains("No songs found.", list.Markup, StringComparison.Ordinal));
        await portal.Songs.SaveAsync(owner.Id, new Song { Title = "O Holy Night", Author = "Adolphe Adam" }, Ct);
        list.Find("#query").Change("holy");
        list.Find("form").Submit();
        list.WaitForAssertion(() => Assert.Contains("Adolphe Adam", list.Markup, StringComparison.Ordinal));
        Assert.Contains("Last used", list.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Notes_library_statistics_and_profile_pages()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var schedule = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        await portal.Notes.SendAsync(member.Id, owner.Id, "Lights are fixed", schedule, cancellationToken: Ct);
        using var context = Context(portal, owner);

        IRenderedComponent<IComponent> notes = context.Render<Notes>();
        notes.WaitForAssertion(() => Assert.Contains("From Mark Member", notes.Markup, StringComparison.Ordinal));
        Assert.Contains("Olivia Owner (yourself)", notes.Markup, StringComparison.Ordinal);
        Button(notes, "Mark as read").Click();
        notes.WaitForAssertion(() => Assert.DoesNotContain(notes.FindAll("button"), b => b.TextContent.Trim() == "Mark as read"));
        notes.Find("#about").Change(schedule.ToString());
        notes.Find("#text").Change("Remember the candles");
        notes.Find("form").Submit();
        notes.WaitForAssertion(() => Assert.Contains("Note to yourself", notes.Markup, StringComparison.Ordinal));
        notes.Find("#about").Change(string.Empty);
        Labelled(notes, "Delete this note?").Click();
        Button(notes, "Yes").Click();
        notes.WaitForAssertion(() => Assert.Contains("The note was deleted.", notes.Markup, StringComparison.Ordinal));

        IRenderedComponent<IComponent> library = context.Render<Library>();
        library.WaitForAssertion(() => Assert.Contains("No files yet.", library.Markup, StringComparison.Ordinal));
        library.FindAll("input[type=file]")[1].Change(string.Empty);
        Assert.Contains(context.JSInterop.Invocations, i => i.Identifier == "cantibeam.upload" && Equals(i.Arguments[1], "/upload/library/media"));
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Media, "cross.png", new MemoryStream(new byte[2048]), Ct);
        var mediaUpload = library.FindComponents<FileUpload>()[1];
        await mediaUpload.Instance.Failed("lost.png", 0, string.Empty);
        library.WaitForAssertion(() => Assert.Contains("lost.png did not arrive", library.Markup, StringComparison.Ordinal));
        await mediaUpload.Instance.Uploaded("cross.png", "{}");
        library.WaitForAssertion(() => Assert.Contains("The file was added.", library.Markup, StringComparison.Ordinal));
        library.WaitForAssertion(() => Assert.Contains("images/cross.png", library.Markup, StringComparison.Ordinal));
        Assert.Contains("2 kB", library.Markup, StringComparison.Ordinal);
        Assert.Contains("/download/library/media/images/cross.png", library.Markup, StringComparison.Ordinal);
        Labelled(library, "Delete images/cross.png?").Click();
        Button(library, "Yes").Click();
        library.WaitForAssertion(() => Assert.Contains("The file was deleted.", library.Markup, StringComparison.Ordinal));

        // A standard presentation goes by its file name, and gets a new file in its place.
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Media, "Welcome.pptx", new MemoryStream([1]), Ct);
        await library.FindComponents<FileUpload>()[2].Instance.Uploaded("Welcome.pptx", "{}");
        library.WaitForAssertion(() => Assert.Contains("/download/library/media/presentations/Welcome.pptx", library.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain(">presentations/Welcome.pptx<", library.Markup, StringComparison.Ordinal);
        Labelled(library, "Replace Welcome.pptx with a new file").Click();
        library.WaitForAssertion(() => Assert.Contains("The new file for Welcome.pptx", library.Markup, StringComparison.Ordinal));
        var replace = library.FindComponents<FileUpload>()[3];
        Assert.False(replace.Find("input").HasAttribute("multiple"));
        replace.Find("input").Change(string.Empty);
        Assert.Contains(context.JSInterop.Invocations, i => i.Identifier == "cantibeam.upload" && Equals(i.Arguments[1], "/upload/library/media?replace=presentations%2FWelcome.pptx"));
        await replace.Instance.Failed("notes.txt", 400, "{\"error\":\"Choose a PowerPoint or PDF file.\"}");
        library.WaitForAssertion(() => Assert.Contains("Choose a PowerPoint or PDF file.", library.Markup, StringComparison.Ordinal));
        await replace.Instance.Uploaded("new.pptx", "{}");
        library.WaitForAssertion(() => Assert.Contains("The standard presentation was replaced.", library.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("The new file for", library.Markup, StringComparison.Ordinal);
        Labelled(library, "Replace Welcome.pptx with a new file").Click();
        Labelled(library, "Replace Welcome.pptx with a new file").Click(); // Again closes it.
        Assert.DoesNotContain("The new file for", library.Markup, StringComparison.Ordinal);
        Labelled(library, "Replace Welcome.pptx with a new file").Click();
        Button(library, "Cancel").Click();
        Assert.DoesNotContain("The new file for", library.Markup, StringComparison.Ordinal);
        Labelled(library, "Replace Welcome.pptx with a new file").Click();
        Labelled(library, "Delete Welcome.pptx?").Click();
        Button(library, "Yes").Click();
        library.WaitForAssertion(() => Assert.Contains("The file was deleted.", library.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("The new file for", library.Markup, StringComparison.Ordinal);
        Assert.Equal("12 bytes", LibrarySection.Size(12));
        Assert.Equal("3 MB", LibrarySection.Size(3 * 1024 * 1024));

        var (app, _) = await portal.LinkAppAsync(owner);
        await portal.Sync.SyncUsageAsync(app, new UsageSyncRequest(0, [new SongUseDto(Guid.NewGuid(), null, "Silent Night", "Mohr", "27333", string.Empty, portal.Portal.Now)]), Ct);
        IRenderedComponent<IComponent> statistics = context.Render<Statistics>();
        statistics.WaitForAssertion(() => Assert.Contains("27333", statistics.Markup, StringComparison.Ordinal));
        statistics.Find("#from").Change("2026-12-07");
        statistics.Find("form").Submit();
        statistics.WaitForAssertion(() => Assert.Contains("The end date must not be before the start date.", statistics.Markup, StringComparison.Ordinal));
        statistics.Find("#to").Change("2026-12-31");
        statistics.Find("form").Submit();
        statistics.WaitForAssertion(() => Assert.Contains("No songs were used in this period.", statistics.Markup, StringComparison.Ordinal));
        statistics.Find("#to").Change("not a date");

        IRenderedComponent<IComponent> home = context.Render<Home>();
        home.WaitForAssertion(() => Assert.Contains("Advent", home.Markup, StringComparison.Ordinal));
        Assert.Contains("Next service · In 7 days", home.Find(".next-service").TextContent, StringComparison.Ordinal);
        Assert.Equal("/schedules/" + schedule + "?edit=true", home.Find(".next-service a.btn-primary").GetAttribute("href"));
        Assert.Contains("Nothing else planned yet.", home.Markup, StringComparison.Ordinal);
        Assert.Equal("/schedules?new=true", home.FindAll("a").First(a => a.TextContent.Trim() == "Plan a schedule").GetAttribute("href"));

        IRenderedComponent<IComponent> profile = context.Render<Profile>();
        profile.WaitForAssertion(() => Assert.NotNull(profile.Find("#name")));
        Assert.NotNull(profile.Find("#note-mails").GetAttribute("checked"));
        profile.Find("#note-mails").Change(false);
        profile.Find("#language").Change("fr");
        profile.Find("form").Submit();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        profile.WaitForAssertion(() => Assert.EndsWith("/account/profile", navigation.Uri, StringComparison.Ordinal));
        Assert.False((await portal.Members.GetProfileAsync(owner.Id, Ct)).NoteMails);
    }

    [Fact]
    public async Task Managing_the_organisation()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        using var context = Context(portal, owner);
        IRenderedComponent<IComponent> page = context.Render<Components.Pages.Organisation>();
        page.WaitForAssertion(() => Assert.Contains("Mark Member", page.Markup, StringComparison.Ordinal));
        Assert.Contains("no two-step verification", page.Markup, StringComparison.Ordinal);

        // The main menu: a row of links, and the same links folded into Menu for narrow screens (the unread count shows
        // on the Notes links and on Menu itself). Songs holds the song library and the song statistics.
        await portal.Notes.SendAsync(member.Id, owner.Id, "Hello", null, cancellationToken: Ct);
        IRenderedComponent<IComponent> menu = context.Render<Components.Layout.NavMenu>();
        menu.WaitForAssertion(() => Assert.Equal(3, menu.FindAll(".badge").Count(b => b.TextContent.StartsWith('1'))));
        var row = menu.Find("nav.nav").QuerySelectorAll("a").Select(a => a.TextContent.Trim()).ToList();
        var folded = menu.Find("details.nav-compact nav").QuerySelectorAll("a").Select(a => a.TextContent.Trim()).ToList();
        Assert.Equal(row, folded);
        Assert.Contains("Bibles & media", row);
        foreach (var songs in new[] { menu.Find("nav.nav details.nav-group"), menu.Find("details.nav-compact details.nav-sub") })
        {
            Assert.Equal("Songs", songs.QuerySelector("summary")!.TextContent.Trim());
            Assert.Equal(["/songs", "/statistics"], songs.QuerySelectorAll("a").Select(a => a.GetAttribute("href")));
            Assert.Equal(["Song library", "Song statistics"], songs.QuerySelectorAll("a").Select(a => a.TextContent.Trim()));
        }

        // On a Songs page, Songs is marked in the row and unfolded in the folded menu.
        Assert.Null(menu.Find("details.nav-sub").GetAttribute("open"));
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/statistics");
        menu.WaitForAssertion(() => Assert.Equal("active", menu.Find("details.nav-group summary").GetAttribute("class")));
        Assert.NotNull(menu.Find("details.nav-sub").GetAttribute("open"));
        Assert.Contains("Menu", menu.Find("details.nav-compact summary").TextContent, StringComparison.Ordinal);
        Assert.Contains("Registered the organisation: St. Example", page.Markup, StringComparison.Ordinal);

        page.Find("#invite").Change("new@example.org");
        page.FindAll("form").First(f => f.QuerySelector("#invite") is not null).Submit();
        page.WaitForAssertion(() => Assert.Contains("new@example.org", page.Markup, StringComparison.Ordinal));
        Labelled(page, "Withdraw the invitation for new@example.org?").Click();
        Button(page, "Yes").Click();
        page.WaitForAssertion(() => Assert.Contains("The invitation was withdrawn.", page.Markup, StringComparison.Ordinal));

        page.FindAll("td input[type=checkbox]").Single().Change(true);
        page.WaitForAssertion(() => Assert.Contains("They may now link apps.", page.Markup, StringComparison.Ordinal));
        Labelled(page, "Make Mark Member an owner? Owners manage settings, members and deletion.").Click();
        Button(page, "Yes").Click();
        page.WaitForAssertion(() => Assert.Contains("They are now an owner.", page.Markup, StringComparison.Ordinal));
        Labelled(page, "Make Mark Member a member instead of an owner?").Click();
        Button(page, "Yes").Click();
        page.WaitForAssertion(() => Assert.Contains("They are no longer an owner.", page.Markup, StringComparison.Ordinal));

        await portal.LinkAppAsync(owner, "Beamer PC");
        page.Find("#org-name").Change("St. Example");
        page.FindAll("form").First(f => f.QuerySelector("#org-name") is not null).Submit();
        page.WaitForAssertion(() => Assert.Contains("Beamer PC", page.Markup, StringComparison.Ordinal));
        Labelled(page, "Unlink Beamer PC? It stops syncing at once.").Click();
        Button(page, "Yes").Click();
        page.WaitForAssertion(() => Assert.Contains("The app was unlinked.", page.Markup, StringComparison.Ordinal));

        page.Find("#ai-provider").Change("Custom");
        page.WaitForAssertion(() => Assert.NotNull(page.Find("#ai-url")));
        page.Find("#ai-url").Change("https://ai.example.org/v1/");
        page.Find("#ai-key").Change("secret");
        page.FindAll("form").First(f => f.QuerySelector("#ai-provider") is not null).Submit();
        page.WaitForAssertion(() => Assert.Contains("A key is stored.", page.Markup, StringComparison.Ordinal));
        Labelled(page, "Remove the stored key?").Click();
        Button(page, "Yes").Click();
        page.WaitForAssertion(() => Assert.Contains("No key is stored yet.", page.Markup, StringComparison.Ordinal));

        Labelled(page, "Remove Mark Member? Their account is deleted at once.").Click();
        Button(page, "Yes").Click();
        page.WaitForAssertion(() => Assert.Contains("The member and their account were removed.", page.Markup, StringComparison.Ordinal));

        Labelled(page, "Delete the organisation and everything in it?").Click();
        Button(page, "Yes").Click();
        page.WaitForAssertion(() => Assert.Contains("This organisation will be deleted", page.Markup, StringComparison.Ordinal));
        Button(page, "Restore the organisation").Click();
        page.WaitForAssertion(() => Assert.Contains("The organisation was restored.", page.Markup, StringComparison.Ordinal));
        _ = member;
    }

    [Fact]
    public async Task Members_see_a_read_only_organisation_and_a_pending_deletion()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        using var context = Context(portal, member);
        IRenderedComponent<IComponent> page = context.Render<Components.Pages.Organisation>();
        page.WaitForAssertion(() => Assert.Contains("Only owners can change these settings.", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Invite someone", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("activity-heading", page.Markup, StringComparison.Ordinal);

        await portal.Organisations.RequestDeletionAsync(owner.Id, Ct);
        IRenderedComponent<IComponent> pending = context.Render<Components.Pages.Organisation>();
        pending.WaitForAssertion(() => Assert.Contains("An owner can still restore it until then.", pending.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void Small_parts_render_on_their_own()
    {
        using var context = new BunitContext();
        Assert.Contains("Ready", context.Render<StatusPill>(p => p.Add(x => x.Status, ScheduleStatus.Final)).Markup, StringComparison.Ordinal);
        Assert.Contains("Draft", context.Render<StatusPill>(p => p.Add(x => x.Status, ScheduleStatus.Draft)).Markup, StringComparison.Ordinal);
        Assert.Contains("Something went wrong", context.Render<Error>().Markup, StringComparison.Ordinal);
        Assert.Contains("Page not found", context.Render<NotFound>().Markup, StringComparison.Ordinal);
        var messages = context.Render<Messages>(p => p.Add(x => x.Error, "Bad").Add(x => x.Status, "Good"));
        Assert.Contains("alert-error", messages.Markup, StringComparison.Ordinal);
        Assert.Contains("alert-ok", messages.Markup, StringComparison.Ordinal);

        context.Render<RedirectToLogin>();
        Assert.Contains("/account/login?returnUrl=", context.Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void Identity_messages_are_translated()
    {
        var errors = new TranslatedIdentityErrors();
        Assert.Equal("Use a password of at least 10 characters.", errors.PasswordTooShort(10).Description);
        Assert.NotEmpty(errors.DefaultError().Description);
        Assert.NotEmpty(errors.PasswordMismatch().Description);
        Assert.NotEmpty(errors.InvalidToken().Description);
        Assert.NotEmpty(errors.InvalidEmail("x").Description);
        Assert.NotEmpty(errors.InvalidUserName("x").Description);
        Assert.NotEmpty(errors.DuplicateEmail("x").Description);
        Assert.NotEmpty(errors.DuplicateUserName("x").Description);
        Assert.NotEmpty(errors.PasswordRequiresUniqueChars(4).Description);
        Assert.NotEmpty(errors.UserLockoutNotEnabled().Description);
        Assert.NotEmpty(errors.RecoveryCodeRedemptionFailed().Description);
    }

    [Theory]
    [InlineData(413, "", "a.mp4 is too large: at most 5 MB.")]
    [InlineData(400, "{\"error\":\"Not allowed.\"}", "Not allowed.")]
    [InlineData(400, "{\"error\":\"\"}", "a.mp4 could not be uploaded. Try again.")]
    [InlineData(500, "[1]", "a.mp4 could not be uploaded. Try again.")]
    [InlineData(502, "<html>bad gateway</html>", "a.mp4 could not be uploaded. Try again.")]
    [InlineData(0, "", "a.mp4 did not arrive: the connection was lost. Try again.")]
    public void A_refused_upload_is_explained(int status, string answer, string expected) =>
        Assert.Equal(expected, FileUpload.Message("a.mp4", status, answer, 5));
    [Fact]
    public async Task Songs_are_suggested_for_a_theme_in_the_schedule_editor()
    {
        await using var portal = await PortalFixture.CreateAsync(NoteAndSongTests.AllowLocalAi);
        var owner = await portal.RegisterAsync();
        await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Author = "John Newton", Lyrics = "Amazing grace, how sweet the sound" }, Ct);
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 20), "Morning service", cancellationToken: Ct);

        // Without an AI service the editor does not offer it.
        using (var plain = Context(portal, owner))
        {
            IRenderedComponent<IComponent> before = plain.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
            before.WaitForAssertion(() => Assert.Equal("Morning service", before.Find("h1").TextContent));
            Retry(before, () => Button(before, "Edit").Click());
            before.WaitForAssertion(() => Assert.NotNull(before.Find("#song-query")));
            Assert.Empty(before.FindAll("#suggest-theme"));
            Retry(before, () => Button(before, "Done").Click());
            before.WaitForAssertion(() => Assert.Empty(before.FindAll("#song-query")));
        }

        using var ai = new FakeAiServer("""{"songs":[{"id":1,"score":9,"reason":"Sings of grace."}]}""");
        await portal.Organisations.UpdateAiAsync(owner.Id, new Cantibeam.Portal.Services.Organisations.AiSettings("Custom", "test", ai.BaseUrl, null), Ct);
        using var context = Context(portal, owner);
        IRenderedComponent<IComponent> page = context.Render<ScheduleEdit>(p => p.Add(x => x.Id, id));
        void Act(Action action) => Retry(page, action);
        page.WaitForAssertion(() => Assert.Equal("Morning service", page.Find("h1").TextContent));
        Act(() => Button(page, "Edit").Click());
        page.WaitForAssertion(() => Assert.NotNull(page.Find("#suggest-theme")));

        // A theme is needed.
        Act(() => page.Find(".suggest-songs form").Submit());
        page.WaitForAssertion(() => Assert.Contains("Enter the theme of the service.", page.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(10));

        Act(() => page.Find("#suggest-theme").Change("Grace"));
        Act(() => page.Find("#suggest-extra").Change("for children"));
        Act(() => page.Find(".suggest-songs form").Submit());
        page.WaitForAssertion(() => Assert.Contains("Sings of grace.", page.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        Assert.Contains("John Newton", page.Find("#songs-suggested").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Enter the theme of the service.", page.Markup, StringComparison.Ordinal);
        page.WaitForAssertion(() => Labelled(page, "Add Amazing Grace").Click());
        page.WaitForAssertion(() => Assert.Contains("Amazing Grace was added.", page.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(10));

        // Nothing that fits is said too.
        ai.Reply = """{"songs":[]}""";
        Act(() => page.Find(".suggest-songs form").Submit());
        page.WaitForAssertion(() => Assert.Contains("No songs in the library fit this theme.", page.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(10));
    }
}

/// <summary>The antiforgery token a page would get from the server.</summary>
internal sealed class TestAntiforgery : Microsoft.AspNetCore.Components.Forms.AntiforgeryStateProvider
{
    public override Microsoft.AspNetCore.Components.Forms.AntiforgeryRequestToken? GetAntiforgeryToken() => new("test-token", "__RequestVerificationToken");
}
