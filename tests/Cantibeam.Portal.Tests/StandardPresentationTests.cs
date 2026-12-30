using Cantibeam.Core.Schedules;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Mobile;
using Cantibeam.Portal.Services.Storage;
using Cantibeam.Portal.ViewModels;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Portal.Tests;

/// <summary>
/// Standard presentations: PowerPoint and PDF files kept in the media library, which a schedule takes a copy of, and
/// which are replaced when they change.
/// </summary>
public sealed class StandardPresentationTests
{
    private static readonly DateOnly Sunday = new(2026, 12, 13);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScheduleEditorViewModel Editor(PortalFixture portal, PortalUser user) =>
        new(FixedAuthentication.For(user), portal.Schedules, portal.Songs, portal.Library, portal.Notes, portal.Sharing, portal.Roles, portal.Availability, portal.Proposals);

    private static async Task<byte[]> BytesAsync(Stream content)
    {
        await using (content)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, Ct);
            return copy.ToArray();
        }
    }

    [Theory]
    [InlineData("presentations/welcome.pptx", true)]
    [InlineData("presentations/Collection 2026.pdf", true)]
    [InlineData("images/welcome.pptx", false)]
    [InlineData("presentations/", false)]
    [InlineData("presentations/a/b.pdf", false)]
    [InlineData("presentations/..", false)]
    [InlineData("welcome.pptx", false)]
    [InlineData(null, false)]
    public void A_standard_presentation_is_a_media_file_in_its_own_folder(string? name, bool expected)
    {
        Assert.Equal(expected, LibraryPath.IsPresentation(name));
        Assert.Equal(expected, LibraryPath.IsPresentation(name) && LibraryPath.IsValid(LibraryFileKind.Media, name));
        Assert.Contains(LibraryPath.PresentationsFolder, LibraryPath.MediaFolders);
    }

    [Fact]
    public async Task Presentations_are_kept_in_the_library_and_replaced_under_their_own_name()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);

        // A presentation added to the media library goes to its own folder, apart from the pictures and videos.
        Assert.Equal("presentations/Welcome.pptx", (await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Media, @"C:\decks\Welcome.pptx", new MemoryStream([1, 2]), Ct)).Name);
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Media, "cross.png", new MemoryStream([9]), Ct);
        Assert.Equal("presentations/Welcome.pptx", Assert.Single(await portal.Library.ListPresentationsAsync(member.Id, Ct)).Name);
        Assert.Equal(2, (await portal.Library.ListFilesAsync(member.Id, LibraryFileKind.Media, Ct)).Count);
        var refused = await Assert.ThrowsAsync<PortalException>(() => portal.Library.UploadAsync(owner.Id, LibraryFileKind.Media, "song.mp3", new MemoryStream([1]), Ct));
        Assert.Equal("Add pictures, videos or presentations to the media library.", refused.Message);

        // A new file takes its place and its name, whatever the new file is called.
        var replaced = await portal.Library.ReplacePresentationAsync(member.Id, "presentations/Welcome.pptx", "Welcome (new version).PPTX", new MemoryStream([3, 4, 5]), Ct);
        Assert.Equal(("presentations/Welcome.pptx", 3L), (replaced.Name, replaced.Size));
        Assert.Equal([3, 4, 5], await BytesAsync((await portal.Library.OpenAsync(owner.Id, LibraryFileKind.Media, "presentations/Welcome.pptx", Ct))!.Value.Content));
        Assert.Single(await portal.Library.ListPresentationsAsync(owner.Id, Ct));

        // Another kind of file gives it that extension: the old file goes, also on the linked apps.
        var asPdf = await portal.Library.ReplacePresentationAsync(owner.Id, "presentations/Welcome.pptx", "export.pdf", new MemoryStream([6]), Ct);
        Assert.Equal("presentations/Welcome.pdf", asPdf.Name);
        Assert.Equal("presentations/Welcome.pdf", Assert.Single(await portal.Library.ListPresentationsAsync(owner.Id, Ct)).Name);
        Assert.Contains(await portal.Sync.ListFilesAsync(owner.OrganisationId, LibraryFileKind.Media, Ct), f => f is { Name: "presentations/Welcome.pptx", Deleted: true });

        // A file of the other kind never takes the place of another standard presentation that has that name.
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Media, "Welcome.pptx", new MemoryStream([7, 7]), Ct);
        var taken = await Assert.ThrowsAsync<PortalException>(() => portal.Library.ReplacePresentationAsync(owner.Id, "presentations/Welcome.pptx", "other.pdf", new MemoryStream([8]), Ct));
        Assert.Equal(("There is already a standard presentation called {0}. Delete that one first, or choose a file of the same kind.", "Welcome.pdf"), (taken.Message, taken.Arguments[0]));
        Assert.Equal([6], await BytesAsync((await portal.Library.OpenAsync(owner.Id, LibraryFileKind.Media, "presentations/Welcome.pdf", Ct))!.Value.Content));
        await portal.Library.DeleteAsync(owner.Id, LibraryFileKind.Media, "presentations/Welcome.pptx", Ct);

        // A picture that an app sent from the folder of presentations is not offered as one.
        await portal.Sync.PutFileAsync(owner.OrganisationId, LibraryFileKind.Media, "presentations/photo.jpg", new MemoryStream([1, 2]), null, Ct);
        Assert.Equal("presentations/Welcome.pdf", Assert.Single(await portal.Library.ListPresentationsAsync(owner.Id, Ct)).Name);
        await portal.Sync.DeleteFileAsync(owner.OrganisationId, LibraryFileKind.Media, "presentations/photo.jpg", Ct);

        // Only a presentation replaces one, and only one that is there.
        Assert.Equal("Choose a PowerPoint or PDF file.",
            (await Assert.ThrowsAsync<PortalException>(() => portal.Library.ReplacePresentationAsync(owner.Id, "presentations/Welcome.pdf", "cross.png", new MemoryStream([1]), Ct))).Message);
        foreach (var name in (string[])["presentations/Welcome.pptx", "presentations/none.pdf", "images/cross.png", "../x.pdf"])
        {
            Assert.Equal(PortalErrorKind.NotFound,
                (await Assert.ThrowsAsync<PortalException>(() => portal.Library.ReplacePresentationAsync(owner.Id, name, "new.pdf", new MemoryStream([1]), Ct))).Kind);
        }

        // Another organisation has its own.
        var other = await portal.RegisterAsync("other@example.org", "Other Church");
        Assert.Empty(await portal.Library.ListPresentationsAsync(other.Id, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Library.ReplacePresentationAsync(other.Id, "presentations/Welcome.pdf", "new.pdf", new MemoryStream([1]), Ct));
    }

    [Fact]
    public async Task A_schedule_takes_its_own_copy_of_a_standard_presentation()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Media, "Welcome.pptx", new MemoryStream([1, 2]), Ct);
        var id = await portal.Schedules.CreateAsync(owner.Id, Sunday, "Morning service", cancellationToken: Ct);

        // Only while editing, like any other file of a schedule.
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.AddStandardPresentationAsync(owner.Id, id, "presentations/Welcome.pptx", Ct));
        var locked = await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct);
        var item = Assert.IsType<PresentationItem>(await portal.Schedules.AddStandardPresentationAsync(owner.Id, id, "presentations/Welcome.pptx", Ct));
        Assert.Equal("Welcome.pptx", item.Title);
        var fileId = OrganisationFiles.FileIdOf(item.Path)!.Value;
        await portal.Schedules.SaveAsync(owner.Id, id, locked.Version, Sunday, "Morning service", ScheduleStatus.Draft, [item], Ct);

        var file = Assert.Single((await portal.Schedules.GetAsync(member.Id, id, Ct)).Files);
        Assert.Equal(("Welcome.pptx", 2L), (file.FileName, file.Size));
        Assert.Equal(64, file.Sha256.Length);
        Assert.Equal(file.Sha256, Assert.Single(await portal.Library.ListPresentationsAsync(owner.Id, Ct)).Sha256);

        // The copy stays as it was when the standard presentation is replaced or deleted.
        await portal.Library.ReplacePresentationAsync(owner.Id, "presentations/Welcome.pptx", "Welcome.pptx", new MemoryStream([7, 8, 9]), Ct);
        Assert.Equal([1, 2], await BytesAsync((await portal.Schedules.OpenFileAsync(member.Id, id, fileId, Ct))!.Value.Content));
        await portal.Library.DeleteAsync(owner.Id, LibraryFileKind.Media, "presentations/Welcome.pptx", Ct);
        Assert.Equal([1, 2], await BytesAsync((await portal.Schedules.OpenFileAsync(member.Id, id, fileId, Ct))!.Value.Content));

        // What is not a standard presentation of the library (any more) is not copied.
        foreach (var name in (string[])["presentations/Welcome.pptx", "presentations/none.pdf", "images/cross.png", string.Empty])
        {
            var error = await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.AddStandardPresentationAsync(owner.Id, id, name, Ct));
            Assert.Equal("This standard presentation is no longer in the library.", error.Message);
        }

        Assert.Single((await portal.Schedules.GetAsync(owner.Id, id, Ct)).Files);
    }

    [Fact]
    public async Task A_presentation_of_a_schedule_becomes_a_standard_presentation()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var id = await portal.Schedules.CreateAsync(owner.Id, Sunday, "Morning service", cancellationToken: Ct);
        var locked = await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct);
        var deck = (PresentationItem)await portal.Schedules.AddFileAsync(owner.Id, id, new MemoryStream([1, 2, 3]), "Collection.pdf", "application/pdf", Ct);
        var picture = (ImageItem)await portal.Schedules.AddFileAsync(owner.Id, id, new MemoryStream([4]), "cross.png", null, Ct);
        await portal.Schedules.SaveAsync(owner.Id, id, locked.Version, Sunday, "Morning service", ScheduleStatus.Draft, [deck, picture], Ct);
        await portal.Schedules.ReleaseLockAsync(owner.Id, id, Ct);

        // Any member may, without editing the schedule: it does not change.
        var saved = await portal.Library.SaveAsStandardAsync(member.Id, id, OrganisationFiles.FileIdOf(deck.Path)!.Value, Ct);
        Assert.Equal(("presentations/Collection.pdf", 3L), (saved.Name, saved.Size));
        Assert.Equal([1, 2, 3], await BytesAsync((await portal.Library.OpenAsync(owner.Id, LibraryFileKind.Media, "presentations/Collection.pdf", Ct))!.Value.Content));
        Assert.Equal(2, (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Files.Count);

        // Again takes the place of the one that is there; a picture is no presentation, and another schedule's file is not found.
        await portal.Library.SaveAsStandardAsync(owner.Id, id, OrganisationFiles.FileIdOf(deck.Path)!.Value, Ct);
        Assert.Single(await portal.Library.ListPresentationsAsync(owner.Id, Ct));
        Assert.Equal("Only a PowerPoint or PDF presentation can be a standard presentation.",
            (await Assert.ThrowsAsync<PortalException>(() => portal.Library.SaveAsStandardAsync(owner.Id, id, OrganisationFiles.FileIdOf(picture.Path)!.Value, Ct))).Message);
        Assert.Equal(PortalErrorKind.NotFound,
            (await Assert.ThrowsAsync<PortalException>(() => portal.Library.SaveAsStandardAsync(owner.Id, id, Guid.NewGuid(), Ct))).Kind);
        var other = await portal.RegisterAsync("other@example.org", "Other Church");
        await Assert.ThrowsAsync<PortalException>(() => portal.Library.SaveAsStandardAsync(other.Id, id, OrganisationFiles.FileIdOf(deck.Path)!.Value, Ct));
        Assert.Empty(await portal.Library.ListPresentationsAsync(other.Id, Ct));
    }

    [Fact]
    public async Task The_editor_adds_standard_presentations_and_takes_over_a_replaced_one()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Media, "Welcome.pptx", new MemoryStream([1, 2]), Ct);
        var id = await portal.Schedules.CreateAsync(owner.Id, Sunday, "Morning service", cancellationToken: Ct);

        var editor = Editor(portal, owner);
        await editor.LoadAsync(id);
        var standard = Assert.Single(editor.StandardPresentations);
        Assert.False(await editor.AddStandardPresentationAsync(standard)); // Not editing yet.
        Assert.True(await editor.BeginEditAsync());
        Assert.True(await editor.AddStandardPresentationAsync(standard));
        var item = Assert.IsType<PresentationItem>(Assert.Single(editor.Items));
        item.Name = "Welcome";
        item.SlideNumbers = "1-3";
        item.ThemeName = "Dark";
        Assert.Same(standard, editor.StandardOf(item));
        Assert.Null(editor.DifferentStandard(item));
        Assert.False(editor.CanBeStandard(item));
        Assert.False(await editor.UseStandardAsync(item)); // Nothing to take over.
        await editor.SaveAsync();

        // Replaced in the library: the schedule says so, and takes the new file over on request, keeping the item as it was.
        await portal.Library.ReplacePresentationAsync(owner.Id, standard.Name, "Welcome v2.pptx", new MemoryStream([5, 6, 7]), Ct);
        editor = Editor(portal, owner);
        await editor.LoadAsync(id);
        item = Assert.IsType<PresentationItem>(Assert.Single(editor.Items));
        Assert.NotNull(editor.DifferentStandard(item));
        Assert.True(editor.CanBeStandard(item));
        Assert.False(await editor.UseStandardAsync(item)); // Not editing.
        Assert.True(await editor.BeginEditAsync());
        Assert.False(await editor.UseStandardAsync(item)); // Editing starts from the schedule as it is now: that item is gone.
        item = Assert.IsType<PresentationItem>(Assert.Single(editor.Items));
        Assert.False(await editor.UseStandardAsync(new TextItem("Welcome", "Hello")));
        Assert.True(await editor.UseStandardAsync(item));
        var updated = Assert.IsType<PresentationItem>(Assert.Single(editor.Items));
        Assert.NotEqual(item.Path, updated.Path);
        Assert.Equal(("Welcome", "1-3", "Dark", "Welcome.pptx"), (updated.Title, updated.SlideNumbers, updated.ThemeName, updated.FileName));
        Assert.Null(editor.DifferentStandard(updated));
        Assert.True(editor.HasChanges);
        await editor.SaveAsync();
        var file = Assert.Single((await portal.Schedules.GetAsync(owner.Id, id, Ct)).Files); // The old copy went with the save.
        Assert.Equal(3, file.Size);

        // The other way round: a file added for this service becomes a standard presentation, or replaces one.
        Assert.True(await editor.BeginEditAsync());
        var own = await portal.Schedules.AddFileAsync(owner.Id, id, new MemoryStream([8]), "Collection.pdf", null, Ct);
        var (path, name) = Services.Planning.ScheduleService.FileOf(own);
        editor.AddUploaded(System.Text.Json.JsonSerializer.Serialize(new { path, name }));
        var collection = editor.Items[^1];
        Assert.Null(editor.StandardOf(collection));
        Assert.True(editor.CanBeStandard(collection));
        Assert.False(await editor.SaveAsStandardAsync(new TextItem("Welcome", "Hello")));
        Assert.True(await editor.SaveAsStandardAsync(collection));
        Assert.Equal(["presentations/Collection.pdf", "presentations/Welcome.pptx"], editor.StandardPresentations.Select(s => s.Name));
        Assert.False(editor.CanBeStandard(collection));
        Assert.Null(editor.Error);

        // A standard presentation that went from the library meanwhile: said, nothing added.
        await portal.Library.DeleteAsync(owner.Id, LibraryFileKind.Media, "presentations/Welcome.pptx", Ct);
        Assert.False(await editor.AddStandardPresentationAsync(editor.StandardPresentations[1]));
        Assert.Equal("This standard presentation is no longer in the library.", editor.Error);
        Assert.Equal(2, editor.Items.Count);
        await editor.SaveAsync();
    }

    [Fact]
    public async Task The_mobile_app_adds_a_standard_presentation_and_makes_one()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var planner = portal.Get<MemberPlanner>();
        await portal.Library.UploadAsync(owner.Id, LibraryFileKind.Media, "Welcome.pptx", new MemoryStream([1, 2]), Ct);
        var id = await portal.Schedules.CreateAsync(owner.Id, Sunday, "Morning service", cancellationToken: Ct);
        Assert.Equal(["Welcome.pptx"], (await planner.ChoicesAsync(owner.Id, Ct)).Presentations);

        await planner.AddItemAsync(owner.Id, id, new NewItemRequest("text", Title: "Notices", Text: "Tea afterwards"), Ct);
        var detail = await planner.AddItemAsync(owner.Id, id, new NewItemRequest(MemberApi.PresentationItem, Title: " Welcome.pptx ", Position: 1), Ct);
        Assert.Equal([("presentation", "Welcome.pptx", false), ("text", "Notices", false)], detail.Items.Select(i => (i.Kind, i.Title, i.CanBeStandard)));
        var unknown = await Assert.ThrowsAsync<PortalException>(() => planner.AddItemAsync(owner.Id, id, new NewItemRequest(MemberApi.PresentationItem, Title: "none.pdf"), Ct));
        Assert.Equal("This standard presentation is no longer in the library.", unknown.Message);
        Assert.Null((await portal.Schedules.GetAsync(owner.Id, id, Ct)).LockedBy); // The schedule is free again after a refusal.

        // A presentation shared from the phone is not a standard one until the member makes it one.
        detail = await planner.AddFileAsync(owner.Id, id, new MemoryStream([3]), "Collection.pdf", "application/pdf", Ct);
        Assert.True(detail.Items[^1].CanBeStandard);
        await Assert.ThrowsAsync<PortalException>(() => planner.MakeStandardAsync(owner.Id, id, 3, "Another title", Ct));
        await Assert.ThrowsAsync<PortalException>(() => planner.MakeStandardAsync(owner.Id, id, 9, null, Ct));
        Assert.Equal("Only a PowerPoint or PDF presentation can be a standard presentation.",
            (await Assert.ThrowsAsync<PortalException>(() => planner.MakeStandardAsync(owner.Id, id, 2, "Notices", Ct))).Message);
        detail = await planner.MakeStandardAsync(owner.Id, id, 3, "Collection.pdf", Ct);
        Assert.False(detail.Items[^1].CanBeStandard);
        Assert.Equal(["Collection.pdf", "Welcome.pptx"], (await planner.ChoicesAsync(owner.Id, Ct)).Presentations);

        // Replaced on the portal: the schedule's copy is the old one. The app asks nothing, so it does not offer to
        // put that old copy in the place of the new file, and does not do so when asked anyway.
        await portal.Library.ReplacePresentationAsync(owner.Id, "presentations/Welcome.pptx", "new.pptx", new MemoryStream([9, 9]), Ct);
        Assert.False((await planner.ScheduleAsync(owner.Id, id, Ct)).Items[0].CanBeStandard);
        await planner.MakeStandardAsync(owner.Id, id, 1, "Welcome.pptx", Ct);
        Assert.Equal([9, 9], await BytesAsync((await portal.Library.OpenAsync(owner.Id, LibraryFileKind.Media, "presentations/Welcome.pptx", Ct))!.Value.Content));

        // Neither when the standard presentation became a PDF meanwhile.
        await portal.Library.ReplacePresentationAsync(owner.Id, "presentations/Welcome.pptx", "new.pdf", new MemoryStream([5]), Ct);
        Assert.False((await planner.ScheduleAsync(owner.Id, id, Ct)).Items[0].CanBeStandard);
        await planner.MakeStandardAsync(owner.Id, id, 1, "Welcome.pptx", Ct);
        Assert.Equal(["Collection.pdf", "Welcome.pdf"], (await planner.ChoicesAsync(owner.Id, Ct)).Presentations);
    }
}
