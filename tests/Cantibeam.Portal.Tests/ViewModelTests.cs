using System.Security.Claims;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.ViewModels;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Components.Authorization;

namespace Cantibeam.Portal.Tests;

/// <summary>A signed-in user for view models.</summary>
internal sealed class FixedAuthentication(Guid? userId) : AuthenticationStateProvider
{
    public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
        userId is { } id
            ? new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id.ToString())], "test"))
            : new ClaimsPrincipal(new ClaimsIdentity())));

    public static CurrentUser For(PortalUser user) => new(new FixedAuthentication(user.Id));
}

public sealed class ViewModelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScheduleEditorViewModel Editor(PortalFixture portal, PortalUser user) => new(FixedAuthentication.For(user), portal.Schedules, portal.Songs, portal.Library, portal.Notes, portal.Sharing, portal.Roles, portal.Availability, portal.Proposals);

    [Fact]
    public async Task The_schedule_editor_edits_one_person_at_a_time()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        var song = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "O Come, O Come, Emmanuel", Lyrics = "O come" }, Ct);

        var editor = Editor(portal, owner);
        await editor.LoadAsync(id);
        Assert.Equal("Advent", editor.Title);

        // Nothing changes outside edit mode.
        editor.AddText("Ignored", "x");
        Assert.Empty(editor.Items);
        await editor.SaveAsync();
        await editor.CancelAsync();
        await editor.RenewAsync();
        await editor.LeaveAsync();
        await editor.AddSongAsync(song);
        editor.AddUploaded("{\"path\":\"portal-file:0123456789abcdef0123456789abcdef.png\",\"name\":\"a.png\"}");
        Assert.Empty(editor.Items);

        Assert.True(await editor.BeginEditAsync());
        editor.AddText("Welcome", "Good morning");
        editor.AddText(" ", "no title");
        Assert.Equal("Enter a title.", editor.Error);
        editor.AddCountdown(string.Empty, 5);
        editor.AddCountdown("Too long", 601);
        Assert.NotNull(editor.Error);
        editor.AddOverview();
        Assert.IsType<OverviewItem>(editor.Items[^1]);
        editor.Remove(editor.Items.Count - 1);
        await editor.SearchSongsAsync("Emmanuel");
        Assert.Single(editor.SongResults);
        await editor.AddSongAsync(song);
        var (path, name) = ScheduleService.FileOf(await portal.Schedules.AddFileAsync(owner.Id, id, new MemoryStream([1, 2, 3]), "cross.png", "image/png", Ct));
        editor.AddUploaded($"{{\"path\":\"{path}\",\"name\":\"{name}\"}}");
        Assert.Equal(4, editor.Items.Count);
        Assert.Equal("cross.png", editor.Items[3].Title);

        // Answers that are not an upload's are refused without adding anything.
        foreach (var answer in new[] { null, "", "{}", "not json", "{\"path\":\"C:/secret.png\",\"name\":\"x.png\"}" })
        {
            editor.AddUploaded(answer);
            Assert.NotNull(editor.Error);
        }

        Assert.Equal(4, editor.Items.Count);
        Assert.True(editor.HasChanges);
        Assert.Equal("♫", ScheduleEditorViewModel.Glyph(editor.Items[2]));
        Assert.Equal("Song", ScheduleEditorViewModel.KindName(editor.Items[2]));

        editor.Move(2, -2);
        Assert.IsType<SongItem>(editor.Items[0]);
        editor.Move(0, -1);
        editor.Move(9, 1);
        editor.Remove(1);
        editor.Remove(17);
        Assert.Equal(3, editor.Items.Count);

        // Someone else cannot edit meanwhile.
        var other = Editor(portal, member);
        await other.LoadAsync(id);
        Assert.False(await other.BeginEditAsync());
        Assert.Contains("Olivia Owner is editing", other.Error, StringComparison.Ordinal);

        await editor.RenewAsync();
        Assert.True(editor.IsEditing);
        editor.Title = "Third Sunday of Advent";
        await editor.SaveAsync();
        Assert.False(editor.IsEditing);
        Assert.Equal("The schedule was saved.", editor.Status);
        Assert.Equal("Third Sunday of Advent", editor.Schedule!.Title);
        Assert.Equal(3, editor.Schedule.Items.Count);

        // Now the member may edit; leaving gives the lock back.
        Assert.True(await other.BeginEditAsync());
        await other.LeaveAsync();
        Assert.True(await editor.BeginEditAsync());
        editor.Remove(0);
        await editor.CancelAsync();
        Assert.Equal(3, editor.Items.Count);

        await editor.SetStatusAsync(ScheduleStatus.Final);
        Assert.Equal(ScheduleStatus.Final, editor.ScheduleState);

        // A ready schedule is not taken for editing, also when the page did not know it was ready: it asks instead,
        // and leaves the schedule free.
        Assert.False(await editor.BeginEditAsync());
        Assert.True(editor.AsksToReopen);
        Assert.False(editor.IsEditing);
        Assert.Null(editor.Schedule!.LockedBy);
        await editor.SetStatusAsync(ScheduleStatus.Draft);
        Assert.False(editor.AsksToReopen);
        Assert.Equal("The schedule is a draft again.", editor.Status);
    }

    [Fact]
    public async Task A_song_not_in_the_library_is_added_from_the_schedule_editor()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        var editor = Editor(portal, owner);
        await editor.LoadAsync(id);
        Assert.Null(editor.SearchedQuery);

        // Outside edit mode nothing happens.
        Assert.False(await editor.AddNewSongAsync("Amazing Grace", null, null));
        Assert.Empty(await portal.Songs.SearchAsync(owner.Id, null, Ct));

        Assert.True(await editor.BeginEditAsync());
        await editor.SearchSongsAsync("  Amazing grace ");
        Assert.Empty(editor.SongResults);
        Assert.Equal("Amazing grace", editor.SearchedQuery);

        Assert.False(await editor.AddNewSongAsync(" ", "John Newton", "x"));
        Assert.Equal("Enter the title of the song.", editor.Error);
        Assert.Empty(editor.Items);

        Assert.True(await editor.AddNewSongAsync(" Amazing Grace ", " John Newton ", "Amazing grace, how sweet the sound"));
        var item = Assert.IsType<SongItem>(Assert.Single(editor.Items));
        Assert.Equal("Amazing Grace", item.Title);
        Assert.True(editor.HasChanges);

        // The song is in the library straight away, even before the schedule is saved.
        var found = Assert.Single(await portal.Songs.SearchAsync(owner.Id, "Amazing", Ct));
        Assert.Equal("John Newton", found.Author);
        await editor.CancelAsync();
        Assert.Single(await portal.Songs.SearchAsync(owner.Id, "Amazing", Ct));

        // A full schedule takes no more songs.
        Assert.True(await editor.BeginEditAsync());
        for (var i = 0; i < Cantibeam.Portal.Services.Planning.ScheduleService.MaxItems; i++)
        {
            editor.AddText("Item " + i, string.Empty);
        }

        Assert.False(await editor.AddNewSongAsync("One too many", null, null));
        Assert.Contains("at most", editor.Error, StringComparison.Ordinal);
        Assert.Single(await portal.Songs.SearchAsync(owner.Id, null, Ct));
    }

    [Fact]
    public async Task The_schedule_editor_notices_a_lost_lock()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        var editor = Editor(portal, owner);
        await editor.LoadAsync(id);
        Assert.True(await editor.BeginEditAsync());
        editor.AddText("Welcome", "Good morning");
        editor.Title = "Advent 1";

        // The page was asleep: the lock ran out and someone else took over. The page shows the saved schedule,
        // and keeps the unsaved changes apart.
        portal.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.True((await portal.Schedules.AcquireLockAsync(member.Id, id, Ct)).Acquired);
        await editor.RenewAsync();
        Assert.False(editor.IsEditing);
        Assert.False(editor.HasChanges);
        Assert.Equal("Mark Member took over editing. The schedule now shows the saved version.", editor.Error);
        Assert.Empty(editor.Items);
        Assert.Equal("Advent 1", editor.Unsaved!.Title);
        Assert.Equal(["Welcome"], editor.Unsaved.Items.Select(i => i.Title));

        // While Mark edits, the changes cannot come back; once he is done they can, and be saved.
        await editor.RestoreUnsavedAsync();
        Assert.False(editor.IsEditing);
        Assert.NotNull(editor.Unsaved);
        await portal.Schedules.ReleaseLockAsync(member.Id, id, Ct);
        await editor.RestoreUnsavedAsync();
        Assert.True(editor.IsEditing);
        Assert.True(editor.HasChanges);
        Assert.Null(editor.Unsaved);
        Assert.Equal(("Advent 1", "Welcome"), (editor.Title, Assert.Single(editor.Items).Title));
        await editor.SaveAsync();
        Assert.Equal("Advent 1", (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Title);

        // Nothing is kept when nothing was changed, and kept changes can be forgotten.
        Assert.True(await editor.BeginEditAsync());
        portal.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.True((await portal.Schedules.AcquireLockAsync(member.Id, id, Ct)).Acquired);
        await editor.RenewAsync();
        Assert.Null(editor.Unsaved);
        await portal.Schedules.ReleaseLockAsync(member.Id, id, Ct);
        Assert.True(await editor.BeginEditAsync());
        editor.Remove(0);
        portal.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.True((await portal.Schedules.AcquireLockAsync(member.Id, id, Ct)).Acquired);
        await editor.RenewAsync();
        Assert.NotNull(editor.Unsaved);
        editor.DiscardUnsaved();
        Assert.Null(editor.Unsaved);

        // The page slept, someone else edited and saved, and the lock was free again when the page woke up:
        // renewing must not let this page save over their work.
        var third = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 27), "Christmas", cancellationToken: Ct);
        var sleeper = Editor(portal, owner);
        await sleeper.LoadAsync(third);
        Assert.True(await sleeper.BeginEditAsync());
        sleeper.AddText("Mine", "Typed before the phone went to sleep");
        portal.Clock.Advance(TimeSpan.FromMinutes(3));
        var lockResult = await portal.Schedules.AcquireLockAsync(member.Id, third, Ct);
        await portal.Schedules.SaveAsync(member.Id, third, lockResult.Version, new DateOnly(2026, 12, 27), "Christmas", ScheduleStatus.Draft, [new TextItem("Theirs", "Saved by Mark")], Ct);
        await portal.Schedules.ReleaseLockAsync(member.Id, third, Ct);
        await sleeper.RenewAsync();
        Assert.False(sleeper.IsEditing);
        Assert.Equal("Someone else changed this schedule while you were away. The schedule now shows their version.", sleeper.Error);
        Assert.Equal(["Theirs"], sleeper.Items.Select(i => i.Title));
        Assert.Null((await portal.Schedules.GetAsync(owner.Id, third, Ct)).LockedBy);
        await sleeper.SaveAsync();
        Assert.Equal(["Theirs"], (await portal.Schedules.GetAsync(owner.Id, third, Ct)).Items.Select(i => i.Title));

        // Deleted while open.
        var second = Editor(portal, owner);
        var other = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 20), "Fourth", cancellationToken: Ct);
        await second.LoadAsync(other);
        Assert.True(await second.BeginEditAsync());
        await portal.Schedules.DeleteAsync(owner.Id, other, Ct);
        await second.RenewAsync();
        Assert.False(second.IsEditing);
        Assert.Equal("This item no longer exists.", second.Error);

        var missing = Editor(portal, owner);
        await missing.LoadAsync(Guid.NewGuid());
        Assert.Null(missing.Schedule);
        Assert.NotNull(missing.Error);
    }

    [Fact]
    public async Task The_schedule_editor_keeps_to_the_item_limit()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Long", cancellationToken: Ct);
        var editor = Editor(portal, owner);
        await editor.LoadAsync(id);
        await editor.BeginEditAsync();
        for (var i = 0; i <= Services.Planning.ScheduleService.MaxItems; i++)
        {
            editor.AddText("Item " + i, string.Empty);
        }

        Assert.Equal(Services.Planning.ScheduleService.MaxItems, editor.Items.Count);
        Assert.Contains("at most", editor.Error, StringComparison.Ordinal);
        editor.AddUploaded("{\"path\":\"portal-file:0123456789abcdef0123456789abcdef.png\",\"name\":\"one.png\"}");
        Assert.Contains("at most", editor.Error, StringComparison.Ordinal);
        Assert.Equal(Services.Planning.ScheduleService.MaxItems, editor.Items.Count);
    }

    [Fact]
    public async Task The_schedule_list_creates_and_deletes()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var list = new SchedulesViewModel(FixedAuthentication.For(owner), portal.Schedules, portal.Portal, portal.Sharing);
        await list.InitializeAsync();
        // The clock says Sunday 6 December 2026: the next Sunday is that same day.
        Assert.Equal(new DateOnly(2026, 12, 6), list.NewDate);
        Assert.False(await list.CreateAsync());
        Assert.Equal("Enter a title for the schedule.", list.Error);

        list.NewTitle = "Advent 2";
        Assert.True(await list.CreateAsync());
        Assert.NotNull(list.Created);
        Assert.Empty(list.NewTitle);
        await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 1, 1), "Past", cancellationToken: Ct);
        await list.LoadAsync();
        Assert.Single(list.Schedules);
        list.ShowPast = true;
        await list.LoadAsync();
        Assert.Equal(2, list.Schedules.Count);
        await list.DeleteAsync(list.Created!.Value);
        Assert.Single(list.Schedules);
        await list.DeleteAsync(Guid.NewGuid());
        Assert.NotNull(list.Error);
    }

    [Fact]
    public async Task A_schedule_starts_from_a_template_or_a_copy_of_an_earlier_one()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var first = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 11, 29), "First Advent", cancellationToken: Ct);
        var editor = Editor(portal, owner);
        await editor.LoadAsync(first);
        await editor.BeginEditAsync();
        editor.AddText("Welcome", "Good morning");
        await editor.SaveAsync();
        Assert.False(await editor.SaveAsTemplateAsync(" "));
        Assert.True(await editor.SaveAsTemplateAsync(" Sunday "));
        Assert.Equal("The template Sunday was saved. Choose it under Start with when you create a schedule.", editor.Status);

        var list = new SchedulesViewModel(FixedAuthentication.For(owner), portal.Schedules, portal.Portal, portal.Sharing);
        await list.InitializeAsync();
        var template = Assert.Single(list.Templates);
        Assert.Equal(first, Assert.Single(list.Earlier).Id); // Past schedules can be copied too.

        // Without a title, the new schedule is named after what it starts from.
        list.StartWith = "template:" + template.Id;
        Assert.True(await list.CreateAsync());
        Assert.Equal(("Sunday", 1), await TitleAndCount(list.Created!.Value));
        Assert.Equal(string.Empty, list.StartWith);

        list.StartWith = "copy:" + first;
        list.NewTitle = "Second Advent";
        Assert.True(await list.CreateAsync());
        Assert.Equal(("Second Advent", 1), await TitleAndCount(list.Created!.Value));

        list.StartWith = SchedulesViewModel.Standard;
        Assert.True(await list.CreateAsync());
        Assert.Equal(("Standard liturgy", Cantibeam.Core.Schedules.ScheduleTemplates.StandardOrder.Count), await TitleAndCount(list.Created!.Value));
        var standard = await portal.Schedules.GetAsync(owner.Id, list.Created!.Value, Ct);
        Assert.Equal("Votum and greeting", standard.Items[1].Title);

        list.StartWith = "nonsense";
        list.NewTitle = "Empty";
        Assert.True(await list.CreateAsync());
        Assert.Equal(("Empty", 0), await TitleAndCount(list.Created!.Value));

        list.StartWith = "template:" + template.Id;
        await list.DeleteTemplateAsync(template.Id);
        Assert.Empty(list.Templates);
        Assert.Equal(string.Empty, list.StartWith);
        Assert.Equal("The template Sunday was deleted.", list.Status);
        await list.DeleteTemplateAsync(template.Id);
        Assert.NotNull(list.Error);

        async Task<(string, int)> TitleAndCount(Guid id)
        {
            var detail = await portal.Schedules.GetAsync(owner.Id, id, Ct);
            return (detail.Title, detail.Items.Count);
        }
    }

    [Fact]
    public async Task The_song_editor_saves_reformats_and_translates()
    {
        await using var portal = await PortalFixture.CreateAsync(NoteAndSongTests.AllowLocalAi);
        var owner = await portal.RegisterAsync();
        var editor = new SongEditorViewModel(FixedAuthentication.For(owner), portal.Songs);
        await editor.LoadAsync(null);
        Assert.False(editor.Exists);
        Assert.False(editor.CanTranslate);
        Assert.False(await editor.SaveAsync());

        editor.Song.Title = "Amazing Grace";
        editor.Song.Lyrics = "Amazing grace\nhow sweet the sound\nthat saved a wretch\nlike me";
        Assert.True(await editor.SaveAsync());
        Assert.True(editor.Exists);
        var grace = editor.Song.SyncId;

        // A new song that looks like one in the library is only saved when asked again.
        var copy = new SongEditorViewModel(FixedAuthentication.For(owner), portal.Songs);
        await copy.LoadAsync(null);
        copy.Song.Title = "Amazing grace!";
        Assert.False(await copy.SaveAsync());
        Assert.Equal("Amazing Grace", Assert.Single(copy.SimilarSongs).Title);
        Assert.False(copy.Exists);
        Assert.True(await copy.SaveAsync(anyway: true));
        Assert.Empty(copy.SimilarSongs);
        Assert.True(await copy.SaveAsync()); // Saving it again is no new song: no check.

        // The slides follow the lyrics as they are typed.
        Assert.Single(editor.Slides);
        editor.LinesPerBlock = 2;
        editor.Reformat();
        Assert.Contains("\n\n", editor.Song.Lyrics, StringComparison.Ordinal);
        Assert.Equal(["Amazing grace", "how sweet the sound"], editor.Slides[0].Lines);
        Assert.Equal(2, editor.Slides.Count);
        editor.LinesPerBlock = 99;
        editor.Reformat();
        Assert.NotNull(editor.Error);

        // Languages are offered in their own names; a typed one takes the spelling of the list.
        Assert.Equal(SongLibraryService.CommonLanguages, editor.Languages);
        editor.NewLanguage = "nederlands";
        editor.AddTranslation();
        Assert.True(editor.Song.Translations.ContainsKey("Nederlands"));
        editor.RemoveTranslation("Nederlands");
        editor.NewLanguage = "Dutch";
        editor.AddTranslation();
        Assert.True(editor.Song.Translations.ContainsKey("Dutch"));
        editor.NewLanguage = "Dutch";
        editor.AddTranslation();
        Assert.NotNull(editor.Error);
        editor.SetTranslation("Dutch", "Genade zo oneindig groot");
        editor.SetTranslation("German", "ignored");
        Assert.Equal("Genade zo oneindig groot", editor.Song.Translations["Dutch"]);
        editor.RemoveTranslation("Dutch");
        editor.RemoveTranslation("Dutch");
        Assert.Empty(editor.Song.Translations);

        // Without an AI service, translating says why not.
        editor.NewLanguage = "German";
        await editor.TranslateAsync();
        Assert.NotNull(editor.Error);

        using var ai = new FakeAiServer("Erstaunliche Gnade");
        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("Custom", "test", ai.BaseUrl, null), Ct);
        await editor.LoadAsync(editor.Song.SyncId);
        Assert.True(editor.CanTranslate);
        editor.NewLanguage = "German";
        await editor.TranslateAsync();
        Assert.Contains("Erstaunliche", editor.Song.Translations["German"], StringComparison.Ordinal);

        // Languages the library uses come first, so the next song gets the same name.
        Assert.True(await editor.SaveAsync());
        await editor.LoadAsync(null);
        Assert.Equal("German", editor.Languages[0]);
        Assert.Equal(SongLibraryService.CommonLanguages.Count + 1, editor.Languages.Count);
        await editor.LoadAsync(copy.Song.SyncId);

        // The list says when each song was last used in a service.
        var list = new SongsViewModel(FixedAuthentication.For(owner), portal.Songs);
        var (app, _) = await portal.LinkAppAsync(owner);
        await portal.Sync.SyncUsageAsync(app, new UsageSyncRequest(0,
        [
            new SongUseDto(Guid.NewGuid(), copy.Song.SyncId, "Amazing grace!", string.Empty, string.Empty, string.Empty, portal.Portal.Now.AddDays(-7)),
            new SongUseDto(Guid.NewGuid(), copy.Song.SyncId, "Amazing grace!", string.Empty, string.Empty, string.Empty, portal.Portal.Now),
        ]), Ct);
        await list.SearchAsync();
        Assert.Equal(portal.Portal.Now, Assert.Single(list.LastUsed).Value);
        Assert.Equal(copy.Song.SyncId, list.LastUsed.Keys.Single());

        await editor.LoadAsync(grace);
        Assert.True(await editor.DeleteAsync());
        Assert.Equal("Amazing grace!", Assert.Single(await portal.Songs.SearchAsync(owner.Id, null, Ct)).Title);
        Assert.True(await copy.DeleteAsync());

        var search = new SongsViewModel(FixedAuthentication.For(owner), portal.Songs) { Query = "grace" };
        await search.SearchAsync();
        Assert.Empty(search.Songs);
        Assert.Equal(0, search.Total);

        // A large library: the list shows the first songs and says how many there are in all.
        for (var i = 0; i < SongLibraryService.SearchLimit + 5; i++)
        {
            await portal.Songs.SaveAsync(owner.Id, new Song { Title = $"Psalm {i:000}" }, Ct);
        }

        search.Query = "psalm";
        await search.SearchAsync();
        Assert.Equal((SongLibraryService.SearchLimit, SongLibraryService.SearchLimit + 5), (search.Songs.Count, search.Total));
    }

    [Fact]
    public async Task Library_statistics_notes_and_profile()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var user = FixedAuthentication.For(owner);

        var library = new LibraryViewModel(user, portal.Library);
        await library.LoadAsync();
        // The page uploads the file itself (Api/Uploads.cs); the view model then shows it.
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Bible, "kjv.xml", new MemoryStream([1, 2]), Ct);
        library.Error = "an earlier error";
        await library.UploadedAsync();
        Assert.Single(library.Bibles);
        Assert.Null(library.Error);
        Assert.StartsWith("The file was added.", library.Status, StringComparison.Ordinal);
        await library.DeleteAsync(LibraryFileKind.Bible, "kjv.xml");
        Assert.Empty(library.Bibles);
        await library.DeleteAsync(LibraryFileKind.Bible, "kjv.xml");
        Assert.NotNull(library.Error);

        var statistics = new StatisticsViewModel(user, portal.Library, portal.Portal);
        await statistics.InitializeAsync();
        Assert.Equal(new DateOnly(2026, 12, 6), statistics.To);
        Assert.Equal("/download/usage?from=2025-12-07&to=2026-12-06", statistics.CsvUrl);
        statistics.From = statistics.To.AddDays(1);
        await statistics.LoadAsync();
        Assert.NotNull(statistics.Error);

        var notes = new NotesViewModel(user, portal.Notes, portal.Members, portal.Schedules);
        await notes.LoadAsync();
        Assert.Equal(owner.Id, notes.RecipientId);
        Assert.Equal(owner.Id, notes.Members[0].Id);
        await notes.SendAsync();
        Assert.NotNull(notes.Error);
        notes.RecipientId = member.Id;
        notes.Text = "Can you bring the song sheets?";
        await notes.SendAsync();
        Assert.Equal("The note was sent.", notes.Status);
        Assert.Empty(notes.Text);
        Assert.Single(notes.Notes);

        var memberNotes = new NotesViewModel(FixedAuthentication.For(member), portal.Notes, portal.Members, portal.Schedules);
        await memberNotes.LoadAsync();
        var note = Assert.Single(memberNotes.Notes);
        await memberNotes.MarkReadAsync(note.Id);
        Assert.True(Assert.Single(memberNotes.Notes).IsRead);
        await memberNotes.DeleteAsync(note.Id);
        Assert.Empty(memberNotes.Notes);
        // Marking a note that is gone changes nothing and is no error.
        await memberNotes.MarkReadAsync(Guid.NewGuid());
        Assert.Null(memberNotes.Error);

        var menu = new NavMenuViewModel(user, portal.Notes, portal.Get<Cantibeam.Portal.Services.Chat.ChatService>(), portal.Organisations);
        await menu.InitializeAsync();
        Assert.Equal(0, menu.UnreadNotes);
        Assert.Equal(0, menu.UnreadChats);
        Assert.Equal(0, menu.Organisation!.LogoVersion);

        var dashboard = new DashboardViewModel(user, portal.Members, portal.Schedules, portal.Notes, portal.Portal, portal.Library, portal.Links, portal.Roles, portal.Availability);
        await dashboard.InitializeAsync();
        Assert.Equal("Olivia Owner", dashboard.Profile!.DisplayName);

        var chat = portal.Get<Cantibeam.Portal.Services.Chat.ChatService>();
        var profile = new ProfileViewModel(user, portal.Members, chat);
        await profile.LoadAsync();
        // The profile photo: the page's script sends it, the page then reads its version; or says why it was refused.
        Assert.Equal(0, profile.PhotoVersion);
        using (var picture = new MemoryStream([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]))
        {
            await chat.SetPhotoAsync(await user.IdAsync(), picture, Ct);
        }

        await profile.PhotoChangedAsync();
        Assert.Equal(1, profile.PhotoVersion);
        Assert.Equal("Your photo was saved.", profile.Status);
        profile.PhotoFailed("Too large.");
        Assert.Equal("Too large.", profile.Error);
        Assert.Null(profile.Status);
        profile.PhotoFailed(" ");
        Assert.Equal("The photo could not be saved. Choose another picture.", profile.Error);
        await profile.RemovePhotoAsync();
        Assert.Equal(0, profile.PhotoVersion);
        Assert.Null(profile.Error);
        Assert.Empty(profile.Language);
        profile.DisplayName = "Olivia O.";
        Assert.False(await profile.SaveAsync());
        profile.Language = "de";
        Assert.True(await profile.SaveAsync());
        Assert.Equal("de", profile.Profile!.EffectiveLanguage);
        profile.DisplayName = " ";
        Assert.False(await profile.SaveAsync());
        Assert.NotNull(profile.Error);
    }

    [Fact]
    public async Task The_organisation_page_manages_members_apps_and_deletion()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var vm = new OrganisationViewModel(FixedAuthentication.For(owner), portal.Organisations, portal.Members, portal.Links, portal.Get<AuditLog>(), portal.Sharing, portal.Get<Cantibeam.Portal.Services.Chat.ChatSafety>());
        await vm.LoadAsync();
        Assert.True(vm.IsOwner);
        Assert.False(vm.DeletionPending);
        Assert.Equal(2, vm.Members.Count);
        Assert.Equal(nameof(Core.Settings.AiProvider.None), vm.AiProviderName);
        Assert.Contains(Core.Settings.AiProvider.Custom, OrganisationViewModel.Providers);

        vm.Name = "St. Example's";
        vm.Language = "nl";
        vm.RetentionDays = 30;
        await vm.SaveSettingsAsync();
        Assert.Equal(("St. Example's", 30), (vm.Organisation!.Name, vm.Organisation.RetentionDays));

        // The logo: the page's script sends it, the page then reads the organisation again; or says why it was refused.
        using (var picture = new MemoryStream([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]))
        {
            await portal.Organisations.SetLogoAsync(owner.Id, picture, Ct);
        }

        await vm.LogoChangedAsync();
        Assert.Equal(1, vm.Organisation.LogoVersion);
        Assert.Equal("The logo was saved.", vm.Status);
        vm.LogoFailed("Too large.");
        Assert.Equal("Too large.", vm.Error);
        vm.LogoFailed(null);
        Assert.Equal("The photo could not be saved. Choose another picture.", vm.Error);
        await vm.RemoveLogoAsync();
        Assert.Equal(0, vm.Organisation.LogoVersion);
        Assert.Equal("The logo was removed.", vm.Status);
        vm.RetentionDays = 0;
        await vm.SaveSettingsAsync();
        Assert.NotNull(vm.Error);

        vm.AiProviderName = "OpenAI";
        vm.AiKey = "sk-test";
        await vm.SaveAiAsync();
        Assert.True(vm.Organisation!.HasAiKey);
        Assert.Empty(vm.AiKey);
        await vm.ClearAiKeyAsync();
        Assert.False(vm.Organisation!.HasAiKey);
        vm.AiProviderName = "None";
        await vm.SaveAiAsync();
        Assert.Equal("None", vm.AiProviderName);

        vm.InviteEmail = "new@example.org";
        await vm.InviteAsync(new Uri("https://portal.test/"));
        Assert.StartsWith("https://portal.test/account/invitation?token=", portal.Mail.Sent[^1].Link!.ToString(), StringComparison.Ordinal);
        var invitation = Assert.Single(vm.Invitations);
        await vm.RevokeInvitationAsync(invitation.Id);
        Assert.Empty(vm.Invitations);

        await vm.SetCanLinkAppsAsync(member.Id, true);
        Assert.True(vm.Members.Single(m => m.Id == member.Id).CanLinkApps);
        await portal.LinkAppAsync(member, "Member PC");
        await vm.LoadAsync();
        var link = Assert.Single(vm.Links);
        await vm.RemoveLinkAsync(link.Id);
        Assert.Empty(vm.Links);
        await vm.SetCanLinkAppsAsync(member.Id, false);

        await vm.SetOwnerAsync(member.Id, true);
        Assert.True(vm.Members.Single(m => m.Id == member.Id).IsOwner);
        await vm.SetOwnerAsync(member.Id, false);
        await vm.RemoveMemberAsync(member.Id);
        Assert.Single(vm.Members);
        await vm.RemoveMemberAsync(member.Id);
        Assert.NotNull(vm.Error);

        await vm.RequestDeletionAsync();
        Assert.True(vm.DeletionPending);
        Assert.True(vm.IsOwner);
        await vm.RestoreAsync();
        Assert.False(vm.DeletionPending);
        Assert.Equal("The organisation was restored.", vm.Status);
    }

    [Fact]
    public async Task Members_see_the_organisation_without_owner_tools()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var vm = new OrganisationViewModel(FixedAuthentication.For(member), portal.Organisations, portal.Members, portal.Links, portal.Get<AuditLog>(), portal.Sharing, portal.Get<Cantibeam.Portal.Services.Chat.ChatSafety>());
        await vm.LoadAsync();
        Assert.False(vm.IsOwner);
        Assert.Empty(vm.Invitations);
        Assert.Empty(vm.Links);
        await vm.SaveSettingsAsync();
        Assert.Equal("You are not allowed to do this.", vm.Error);
    }

    [Fact]
    public async Task An_owner_turns_assistants_on_and_off()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var vm = new OrganisationViewModel(FixedAuthentication.For(owner), portal.Organisations, portal.Members, portal.Links, portal.Get<AuditLog>(), portal.Sharing, portal.Get<Cantibeam.Portal.Services.Chat.ChatSafety>());
        await vm.LoadAsync();
        Assert.False(vm.Organisation!.McpEnabled);

        await vm.SetAssistantsAsync(true);
        Assert.True(vm.Organisation!.McpEnabled);
        Assert.Equal("AI assistants are turned on.", vm.Status);

        // A member without the right to link apps now sees the linked apps, for their assistants.
        var memberVm = new OrganisationViewModel(FixedAuthentication.For(member), portal.Organisations, portal.Members, portal.Links, portal.Get<AuditLog>(), portal.Sharing, portal.Get<Cantibeam.Portal.Services.Chat.ChatSafety>());
        await memberVm.LoadAsync();
        Assert.True(memberVm.ShowsLinks);
        await memberVm.SetAssistantsAsync(false);
        Assert.Equal("You are not allowed to do this.", memberVm.Error);

        await vm.SetAssistantsAsync(false);
        Assert.False(vm.Organisation!.McpEnabled);
        Assert.Equal("AI assistants are turned off and disconnected.", vm.Status);
        await memberVm.LoadAsync();
        Assert.False(memberVm.ShowsLinks);
    }

    [Fact]
    public async Task The_consent_page_links_an_app()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var challenge = Secrets.PkceChallenge(new string('v', 50));
        const string redirect = "http://127.0.0.1:5000/callback";

        var bad = new ConsentViewModel(FixedAuthentication.For(owner), portal.Links, portal.Members);
        await bad.LoadAsync("other", redirect, "code", challenge, "S256");
        Assert.NotNull(bad.RequestError);
        Assert.Null(bad.Profile);

        var vm = new ConsentViewModel(FixedAuthentication.For(owner), portal.Links, portal.Members);
        await vm.LoadAsync(SyncApi.DesktopClientId, redirect, "code", challenge, "S256");
        Assert.Null(vm.RequestError);
        var target = await vm.ApproveAsync("  ", redirect, challenge, "s t");
        Assert.StartsWith(redirect + "?code=", target, StringComparison.Ordinal);
        Assert.EndsWith("&state=s%20t", target, StringComparison.Ordinal);
        var code = Uri.UnescapeDataString(target!.Split("code=")[1].Split('&')[0]);
        await portal.Links.ExchangeCodeAsync(code, new string('v', 50), redirect, SyncApi.DesktopClientId, Ct);
        Assert.Equal("Cantibeam", Assert.Single(await portal.Links.ListAsync(owner.Id, Ct)).DeviceName);
        Assert.Equal(redirect + "?error=access_denied", ConsentViewModel.Deny(redirect, null));

        var refused = new ConsentViewModel(FixedAuthentication.For(member), portal.Links, portal.Members);
        await refused.LoadAsync(SyncApi.DesktopClientId, redirect, "code", challenge, "S256");
        Assert.False(refused.Profile!.MayLinkApps);
        Assert.Null(await refused.ApproveAsync("PC", redirect, challenge, null));
        Assert.NotNull(refused.Error);
    }

    [Fact]
    public async Task View_models_need_a_signed_in_user()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var nobody = new CurrentUser(new FixedAuthentication(null));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(nobody.IdAsync);
        Assert.Null(CurrentUser.IdOf(null));
        var menu = new NavMenuViewModel(nobody, portal.Notes, portal.Get<Cantibeam.Portal.Services.Chat.ChatService>(), portal.Organisations);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(menu.InitializeAsync);
        Assert.False(menu.IsBusy);
    }

    [Fact]
    public async Task Changes_are_saved_while_editing_and_can_be_undone()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        var editor = Editor(portal, owner);
        await editor.LoadAsync(id);
        Assert.False(await editor.AutosaveAsync()); // Not editing.
        Assert.True(await editor.BeginEditAsync());
        Assert.False(await editor.AutosaveAsync()); // Nothing changed.

        // Done without changes only gives the lock back.
        await editor.SaveAsync();
        Assert.False(editor.IsEditing);
        Assert.Null(editor.Status);
        Assert.Equal(1, (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Version);

        // A picture removed while editing keeps its file until Done, so undo can bring it back.
        Assert.True(await editor.BeginEditAsync());
        var (path, name) = ScheduleService.FileOf(await portal.Schedules.AddFileAsync(owner.Id, id, new MemoryStream([1, 2, 3]), "cross.png", "image/png", Ct));
        editor.AddUploaded($"{{\"path\":\"{path}\",\"name\":\"{name}\"}}");
        editor.AddText("Welcome", string.Empty);
        Assert.True(await editor.AutosaveAsync());
        Assert.False(editor.HasChanges);
        Assert.NotNull(editor.SavedAt);
        Assert.True(editor.IsEditing);
        await editor.UndoChangesAsync(); // Back to the empty schedule; the picture's file goes with the save.
        Assert.Equal("Your changes were undone.", editor.Status);
        Assert.False(editor.IsEditing);
        var undone = await portal.Schedules.GetAsync(owner.Id, id, Ct);
        Assert.Equal((0, 0), (undone.Items.Count, undone.Files.Count));

        Assert.True(await editor.BeginEditAsync());
        (path, name) = ScheduleService.FileOf(await portal.Schedules.AddFileAsync(owner.Id, id, new MemoryStream([1, 2, 3]), "star.png", "image/png", Ct));
        editor.AddUploaded($"{{\"path\":\"{path}\",\"name\":\"{name}\"}}");
        Assert.True(await editor.AutosaveAsync());
        editor.Remove(0);
        Assert.True(await editor.AutosaveAsync());
        Assert.Single((await portal.Schedules.GetAsync(owner.Id, id, Ct)).Files);
        await editor.SaveAsync();
        Assert.Equal("The schedule was saved.", editor.Status);
        Assert.Empty((await portal.Schedules.GetAsync(owner.Id, id, Ct)).Files);

        // Undo before anything was saved only gives the lock back.
        Assert.True(await editor.BeginEditAsync());
        editor.AddText("Never saved", string.Empty);
        await editor.UndoChangesAsync();
        Assert.False(editor.IsEditing);
        Assert.Empty((await portal.Schedules.GetAsync(owner.Id, id, Ct)).Items);

        // A refused save is shown and the changes stay unsaved; a lost lock stops editing and keeps them.
        Assert.True(await editor.BeginEditAsync());
        editor.Title = " ";
        editor.MarkChanged();
        Assert.False(await editor.AutosaveAsync());
        Assert.Equal("Enter a title for the schedule.", editor.Error);
        Assert.True(editor.HasChanges && editor.IsEditing);
        editor.Title = "Advent 2";
        editor.MarkChanged();
        portal.Clock.Advance(TimeSpan.FromMinutes(3));
        var member = await portal.AddMemberAsync(owner);
        Assert.True((await portal.Schedules.AcquireLockAsync(member.Id, id, Ct)).Acquired);
        Assert.False(await editor.AutosaveAsync());
        Assert.False(editor.IsEditing);
        Assert.Equal("Advent 2", editor.Unsaved?.Title);
        Assert.Equal("Advent", (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Title);
    }

    [Fact]
    public async Task A_song_corrected_in_the_library_can_be_updated_in_the_schedule()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var songId = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Lyrics = "Amazing grace how sweet the sond" }, Ct);
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        var editor = Editor(portal, owner);
        await editor.LoadAsync(id);
        Assert.True(await editor.BeginEditAsync());
        await editor.AddSongAsync(songId);
        editor.AddText("Welcome", string.Empty);
        editor.Items[0].ThemeName = "Blue";
        ((SongItem)editor.Items[0]).Translation = "Dutch";
        await editor.SaveAsync();
        Assert.Null(editor.DifferentInLibrary(editor.Items[0]));

        // The typo is fixed in the library: the schedule shows it has an older copy.
        var library = await portal.Songs.GetAsync(owner.Id, songId, Ct);
        library.Lyrics = "Amazing grace how sweet the sound";
        await portal.Songs.SaveAsync(owner.Id, library, Ct);
        await editor.LoadAsync(id);
        Assert.Equal("Amazing grace how sweet the sound", editor.DifferentInLibrary(editor.Items[0])?.Lyrics);
        Assert.Null(editor.DifferentInLibrary(editor.Items[1]));
        Assert.False(editor.UpdateFromLibrary(editor.Items[0])); // Not editing.

        Assert.True(await editor.BeginEditAsync());
        Assert.True(editor.UpdateFromLibrary(editor.Items[0]));
        var updated = Assert.IsType<SongItem>(editor.Items[0]);
        Assert.Equal(("Amazing grace how sweet the sound", "Dutch", "Blue"), (updated.Song.Lyrics, updated.Translation, updated.ThemeName));
        Assert.Null(editor.DifferentInLibrary(updated));
        Assert.False(editor.UpdateFromLibrary(updated));
        await editor.SaveAsync();
        await editor.LoadAsync(id);
        Assert.Null(editor.DifferentInLibrary(editor.Items[0]));

        // A song deleted from the library has nothing newer.
        library.Lyrics = "Changed again";
        await portal.Songs.SaveAsync(owner.Id, library, Ct);
        await portal.Songs.DeleteAsync(owner.Id, songId, Ct);
        await editor.LoadAsync(id);
        Assert.Null(editor.DifferentInLibrary(editor.Items[0]));
    }

    [Fact]
    public async Task Lyrics_change_in_the_schedule_only_unless_the_library_is_asked_for()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var songId = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Author = "John Newton", Lyrics = "Original" }, Ct);
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        var editor = Editor(portal, owner);
        await editor.LoadAsync(id);
        Assert.True(await editor.BeginEditAsync());
        await editor.AddSongAsync(songId);
        editor.Items[0].ThemeName = "Blue";
        ((SongItem)editor.Items[0]).Translation = "Dutch";
        Assert.True(editor.IsInLibrary(editor.Items[0])); // Also for a song added a moment ago.

        // For this service only: the library keeps its lyrics, and the choices made for the item stay.
        Assert.True(await editor.UpdateSongAsync(editor.Items[0], "1", "This service", inLibrary: false));
        var item = Assert.IsType<SongItem>(editor.Items[0]);
        Assert.Equal(("This service", "1", "Dutch", "Blue"), (item.Song.Lyrics, item.Verses, item.Translation, item.ThemeName));
        Assert.Equal("Original", (await portal.Songs.GetAsync(owner.Id, songId, Ct)).Lyrics);
        Assert.Equal("Original", editor.DifferentInLibrary(item)?.Lyrics);

        // In the library too: only the lyrics change there, not details corrected in the meantime.
        var library = await portal.Songs.GetAsync(owner.Id, songId, Ct);
        library.Author = "J. Newton";
        await portal.Songs.SaveAsync(owner.Id, library, Ct);
        Assert.True(await editor.UpdateSongAsync(editor.Items[0], null, "Everywhere", inLibrary: true));
        library = await portal.Songs.GetAsync(owner.Id, songId, Ct);
        Assert.Equal(("Everywhere", "J. Newton"), (library.Lyrics, library.Author));

        // Lyrics someone else changed in the library are not replaced without saying so.
        library.Lyrics = "Someone else";
        await portal.Songs.SaveAsync(owner.Id, library, Ct);
        Assert.False(await editor.UpdateSongAsync(editor.Items[0], null, "Mine", inLibrary: true));
        Assert.StartsWith("Someone changed these lyrics", editor.Error, StringComparison.Ordinal);
        Assert.Equal("Someone else", (await portal.Songs.GetAsync(owner.Id, songId, Ct)).Lyrics);
        Assert.Equal("Everywhere", ((SongItem)editor.Items[0]).Song.Lyrics);
        Assert.True(await editor.UpdateSongAsync(editor.Items[0], null, "Mine", inLibrary: true));
        Assert.Equal("Mine", (await portal.Songs.GetAsync(owner.Id, songId, Ct)).Lyrics);

        await editor.SaveAsync();
        await editor.LoadAsync(id);
        Assert.Equal("Mine", Assert.IsType<SongItem>(editor.Items[0]).Song.Lyrics);
        Assert.False(await editor.UpdateSongAsync(editor.Items[0], null, "Not editing", inLibrary: true));
    }

    [Fact]
    public async Task The_overview_shows_the_next_service_and_drafts_due_this_week()
    {
        await using var portal = await PortalFixture.CreateAsync(); // The clock says Sunday 6 December 2026.
        var owner = await portal.RegisterAsync();
        var user = FixedAuthentication.For(owner);
        var dashboard = new DashboardViewModel(user, portal.Members, portal.Schedules, portal.Notes, portal.Portal, portal.Library, portal.Links, portal.Roles, portal.Availability);
        await dashboard.InitializeAsync();
        Assert.Null(dashboard.Next);
        Assert.Empty(dashboard.DraftsDue);
        Assert.Equal(new DateOnly(2026, 12, 6), dashboard.Today);

        await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 11, 29), "Past", cancellationToken: Ct);
        await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 6), "Today", ScheduleStatus.Final, Ct);
        await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 10), "Thursday", cancellationToken: Ct);
        await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Next Sunday", cancellationToken: Ct);
        await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 14), "Monday", cancellationToken: Ct);
        await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 12), "Saturday", ScheduleStatus.Final, Ct);
        await dashboard.InitializeAsync();
        Assert.Equal("Today", dashboard.Next?.Title);
        Assert.Equal(["Thursday", "Next Sunday"], dashboard.DraftsDue.Select(s => s.Title));
        Assert.Equal(["Thursday", "Saturday", "Next Sunday", "Monday"], dashboard.Upcoming.Select(s => s.Title));
    }

    [Fact]
    public async Task Owners_of_a_new_organisation_get_a_getting_started_list()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        DashboardViewModel Dashboard(PortalUser who) => new(FixedAuthentication.For(who), portal.Members, portal.Schedules, portal.Notes, portal.Portal, portal.Library, portal.Links, portal.Roles, portal.Availability);
        var dashboard = Dashboard(owner);
        bool[] Done() => [.. dashboard.Setup.Select(s => s.Done)];
        await dashboard.InitializeAsync();
        Assert.Equal(4, dashboard.Setup.Count);
        Assert.Equal([false, false, false, false], Done());
        Assert.Equal("/schedules?new=true", dashboard.Setup[3].Href);

        var member = await portal.AddMemberAsync(owner);
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Bible, "Test.xml", new MemoryStream(System.Text.Encoding.UTF8.GetBytes(TestBibles.Xml)), Ct);
        await dashboard.InitializeAsync();
        Assert.Equal([true, true, false, false], Done());

        // Members never see it; owners see it until every step is done.
        var asMember = Dashboard(member);
        await asMember.InitializeAsync();
        Assert.Empty(asMember.Setup);
        await portal.LinkAppAsync(owner);
        await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        await dashboard.InitializeAsync();
        Assert.Empty(dashboard.Setup);
    }

    [Fact]
    public async Task Leaving_saves_the_last_changes()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        var editor = Editor(portal, owner);
        await editor.LoadAsync(id);
        Assert.True(await editor.BeginEditAsync());
        editor.AddText("Welcome", string.Empty);
        await editor.LeaveAsync();
        Assert.False(editor.IsEditing);
        var saved = await portal.Schedules.GetAsync(owner.Id, id, Ct);
        Assert.Equal(("Welcome", null), (Assert.Single(saved.Items).Title, saved.LockedBy));

        // When the lock was lost meanwhile, leaving gives nothing back and saves nothing.
        var other = Editor(portal, owner);
        await other.LoadAsync(id);
        Assert.True(await other.BeginEditAsync());
        other.AddText("Lost", string.Empty);
        portal.Clock.Advance(TimeSpan.FromMinutes(3));
        var member = await portal.AddMemberAsync(owner);
        Assert.True((await portal.Schedules.AcquireLockAsync(member.Id, id, Ct)).Acquired);
        await other.LeaveAsync();
        Assert.False(other.IsEditing);
        Assert.NotNull((await portal.Schedules.GetAsync(owner.Id, id, Ct)).LockedBy);
        Assert.Single((await portal.Schedules.GetAsync(owner.Id, id, Ct)).Items);
    }

    [Fact]
    public async Task Items_are_changed_in_place_and_added_where_chosen()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Bible, "Test.xml", new MemoryStream(System.Text.Encoding.UTF8.GetBytes(TestBibles.Xml)), Ct);
        var editor = Editor(portal, owner);
        await editor.LoadAsync(id);
        await editor.LoadBiblesAsync();
        Assert.True(await editor.BeginEditAsync());
        editor.AddText("Welcome", "Good morning");
        editor.AddCountdown(string.Empty, 5);
        Assert.True(await editor.AddPassageAsync(null, "John 3:16"));
        Assert.Equal("John 3:16", Assert.IsType<BiblePassageItem>(editor.LastAdded).Reference);

        // Changed where they are, keeping their place and theme.
        editor.Items[0].ThemeName = "Blue";
        (((TextItem)editor.Items[0]).AdvanceSeconds, ((TextItem)editor.Items[0]).Loop) = (9, true);
        Assert.True(editor.UpdateText(editor.Items[0], " Welcome everyone ", "Coffee after the service"));
        var welcome = Assert.IsType<TextItem>(editor.Items[0]);
        Assert.Equal(("Welcome everyone", "Coffee after the service", "Blue"), (welcome.Name, welcome.Text, welcome.ThemeName));
        Assert.Equal((9, true), (welcome.AdvanceSeconds, welcome.Loop));
        Assert.False(editor.UpdateText(welcome, " ", "x"));
        Assert.Equal("Enter a title.", editor.Error);
        Assert.False(editor.UpdateText(editor.Items[1], "Not text", "x"));

        Assert.True(editor.UpdateCountdown(editor.Items[1], "Start", 10));
        Assert.Equal(TimeSpan.FromMinutes(10), Assert.IsType<CountdownItem>(editor.Items[1]).Spec.Duration);
        Assert.False(editor.UpdateCountdown(editor.Items[1], "Start", 0));
        Assert.Contains("between 1 and 600", editor.Error, StringComparison.Ordinal);

        Assert.True(await editor.UpdatePassageAsync(editor.Items[2], null, "John 3:16-17"));
        Assert.Equal(2, Assert.IsType<BiblePassageItem>(editor.Items[2]).Verses.Count);
        Assert.False(await editor.UpdatePassageAsync(editor.Items[2], null, "not a reference"));
        Assert.False(await editor.UpdatePassageAsync(editor.Items[0], null, "John 3:16"));

        // New items go after the chosen one, one after the other, and at the start when asked.
        editor.InsertAfter = editor.Items[0];
        editor.AddText("Prayer", string.Empty);
        editor.AddText("Reading", string.Empty);
        Assert.Equal(["Welcome everyone", "Prayer", "Reading", "Start"], editor.Items.Take(4).Select(i => i.Title));
        editor.InsertAtStart = true;
        editor.AddText("Prelude", string.Empty);
        editor.AddText("Call to worship", string.Empty);
        Assert.Equal(["Prelude", "Call to worship", "Welcome everyone"], editor.Items.Take(3).Select(i => i.Title));

        // A removed item comes back in its place, once.
        Assert.False(editor.UndoRemove());
        editor.Remove(1);
        Assert.Equal(("Call to worship", 1), (editor.LastRemoved?.Item.Title, editor.LastRemoved?.Index));
        Assert.True(editor.UndoRemove());
        Assert.Equal("Call to worship", editor.Items[1].Title);
        Assert.False(editor.UndoRemove());

        // Removing the insert point moves it to the item before; a changed item stays the insert point.
        editor.Remove(1);
        Assert.Equal("Prelude", editor.InsertAfter?.Title);
        Assert.True(editor.UpdateText(editor.Items[0], "Organ prelude", string.Empty));
        Assert.Equal("Organ prelude", editor.InsertAfter?.Title);
        editor.Remove(0);
        Assert.Null(editor.InsertAfter);
        editor.AddText("Blessing", string.Empty);
        Assert.Equal("Blessing", editor.Items[^1].Title);

        await editor.SaveAsync();
        Assert.Equal(["Welcome everyone", "Prayer", "Reading", "Start", "John 3:16-17 (Test Bible)", "Blessing"],
            (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Items.Select(i => i.Title));
    }

    [Fact]
    public async Task A_bible_passage_is_added_from_a_bible_in_the_library()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        var editor = Editor(portal, owner);
        await editor.LoadAsync(id);
        await editor.LoadBiblesAsync();
        Assert.Empty(editor.Bibles);
        Assert.False(await editor.AddPassageAsync(null, "John 3:16")); // Not editing.
        Assert.True(await editor.BeginEditAsync());

        Assert.False(await editor.AddPassageAsync(null, "John 3:16"));
        Assert.Contains("no Bibles", editor.Error, StringComparison.Ordinal);

        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Bible, "Test.xml", new MemoryStream(System.Text.Encoding.UTF8.GetBytes(TestBibles.Xml)), Ct);
        await editor.LoadBiblesAsync();
        Assert.Equal(["Test.xml"], editor.Bibles);
        foreach (var bad in new[] { null, "", "not a reference" })
        {
            Assert.False(await editor.AddPassageAsync(null, bad));
            Assert.Contains("John 3:16-18", editor.Error, StringComparison.Ordinal);
        }

        Assert.True(await editor.AddPassageAsync(null, "John 3:16-17"));
        Assert.Null(editor.Error);
        var passage = Assert.IsType<Cantibeam.Core.Schedules.BiblePassageItem>(Assert.Single(editor.Items));
        Assert.Equal(2, passage.Verses.Count);
        Assert.True(editor.HasChanges);
        Assert.False(await editor.AddPassageAsync("Test.xml", "Revelation 22:21"));
        Assert.Contains("was not found in this Bible", editor.Error, StringComparison.Ordinal);

        // With two Bibles one must be chosen; one that cannot be read or no longer exists is refused.
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Bible, "Broken.xml", new MemoryStream("<XMLBIBLE><BIBLEBOOK"u8.ToArray()), Ct);
        await editor.LoadBiblesAsync();
        Assert.Equal(["Broken.xml", "Test.xml"], editor.Bibles);
        Assert.False(await editor.AddPassageAsync(" ", "John 3:16"));
        Assert.Equal("Choose a Bible.", editor.Error);
        Assert.False(await editor.AddPassageAsync("Broken.xml", "John 3:16"));
        Assert.Contains("could not be read", editor.Error, StringComparison.Ordinal);
        Assert.False(await editor.AddPassageAsync("Gone.xml", "John 3:16"));
        Assert.NotNull(editor.Error);
        Assert.True(await editor.AddPassageAsync(" Test.xml ", "John 3:16"));
        Assert.Equal(2, editor.Items.Count);

        // Search: an emptied field forgets the last search.
        await editor.SearchSongsAsync("x");
        editor.ClearSearch();
        Assert.Null(editor.SearchedQuery);
        Assert.Empty(editor.SongResults);
    }
}
