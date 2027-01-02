using Bunit;
using Cantibeam.Mobile.Ui.Layout;
using Cantibeam.Mobile.Ui.Pages;
using Cantibeam.Mobile.Ui.Services;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>The chat pages of the mobile app, against a real portal, with a second member on another phone.</summary>
public sealed partial class MobileAppTests
{
    private const string ChatPassword = "our little secret";
    private static readonly byte[] SmallPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9, 9, 9, 9];

    /// <summary>Another member's phone, doing what the app does but by hand.</summary>
    private sealed class OtherPhone(FakePhone phone, Guid userId) : IDisposable
    {
        private NewChatIdentity? _keys;

        public ChatClient Chat { get; } = new(phone.Portal);

        public MemberClient Member { get; } = new(phone.Portal);

        public async Task SetUpAsync(bool replace = false)
        {
            _keys = ChatCrypto.CreateIdentity("marks chat password", ChatApi.MinIterations);
            var i = _keys.Identity;
            await Chat.SetIdentityAsync(new SetIdentityRequest(i.PublicKey, i.WrappedPrivateKey, i.Salt, i.Iterations, replace), Ct);
        }

        public async Task<byte[]?> KeyAsync(Guid chat)
        {
            var detail = await Chat.GetAsync(chat, Ct);
            return detail.Keys.FirstOrDefault(k => k.Version == detail.KeyVersion) is { } key
                ? ChatCrypto.UnwrapKey(key.Envelope, _keys!.PrivateKey, chat, key.Version)
                : null;
        }

        public async Task<List<string?>> ReadAsync(Guid chat)
        {
            var key = await KeyAsync(chat);
            var page = await Chat.MessagesAsync(chat, cancellationToken: Ct);
            return [.. page.Messages.Where(m => m.Kind == "text" && !m.Deleted).Select(m => key is null ? null : ChatCrypto.Decrypt(key, chat, m)?.Text)];
        }

        public async Task SayAsync(Guid chat, string text)
        {
            var detail = await Chat.GetAsync(chat, Ct);
            var key = (await KeyAsync(chat))!;
            await Chat.SendAsync(chat, new NewChatMessageRequest(Guid.NewGuid(), detail.KeyVersion, ChatCrypto.Encrypt(key, chat, detail.KeyVersion, userId, new ChatContent(text))), Ct);
        }

        /// <summary>Gives the chat's key to members who wait for it, as any open device does.</summary>
        public async Task ShareAsync(Guid chat)
        {
            var detail = await Chat.GetAsync(chat, Ct);
            var key = (await KeyAsync(chat))!;
            await Chat.PutKeysAsync(chat, new ChatKeysRequest(detail.KeyVersion, detail.Members.Where(m => !m.HasKey && m.PublicKey is not null)
                .ToDictionary(m => m.UserId, m => ChatCrypto.WrapKey(key, m.PublicKey!, chat, detail.KeyVersion))), Ct);
        }

        public void Dispose() => phone.Dispose();
    }

    private static async Task<(BunitContext App, TestPhone Phone, ChatSession Chat, PortalUser Owner, PortalUser Mark, OtherPhone Marks)> ChatAppAsync(WebFixture web)
    {
        var (app, phone, _) = await LinkedAsync(web);
        var owner = await OwnerAsync(web);
        var mark = await AddMemberAsync(web, owner);
        var chat = app.Services.GetRequiredService<ChatSession>();
        chat.PollInterval = TimeSpan.FromMilliseconds(150);
        return (app, phone, chat, owner, mark, new OtherPhone(await FakePhone.LinkedAsync(web, mark.Id), mark.Id));
    }

    /// <summary>Waits for something that happens without the page on screen being drawn again.</summary>
    private static async Task UntilAsync(Func<Task<bool>> check)
    {
        for (var i = 0; i < 200; i++)
        {
            if (await check())
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        Assert.Fail("It did not happen in time.");
    }

    private static IRenderedComponent<ChatView> Open(BunitContext app, Guid id) => app.Render<ChatView>(p => p.Add(c => c.Id, id));

    [Fact]
    public async Task A_security_code_that_changed_is_said_in_the_chat_without_asking_anything()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, chat, _, mark, marks) = await ChatAppAsync(web);
        await using var _1 = app;
        using var _2 = marks;
        await marks.SetUpAsync();
        await chat.StartAsync(Ct);
        await chat.SetUpAsync(ChatPassword, false, Ct);
        var id = await chat.CreateAsync("direct", null, [mark.Id], (await chat.ChoicesAsync(Ct)).People, cancellationToken: Ct);

        // The first time a code is seen there is nothing to say; the phone remembers it.
        Assert.Empty((await chat.OpenAsync(id, Ct)).CodeChanges);
        var kept = phone.Stored[ChatSession.CodesName];
        Assert.StartsWith(id.ToString("N") + mark.Id.ToString("N") + "=", kept, StringComparison.Ordinal);
        Assert.Empty((await chat.OpenAsync(id, Ct)).CodeChanges);

        // Mark sets a new chat password: the chat's own line says so, and no second notice is added.
        await marks.SetUpAsync(replace: true);
        var told = await chat.OpenAsync(id, Ct);
        Assert.Contains(told.Lines, l => l.Message.Event == ChatApi.Events.NewKeys);
        Assert.Empty(told.CodeChanges);
        Assert.NotEqual(kept, phone.Stored[ChatSession.CodesName]);

        // A key that changed without such a line (a portal that keeps quiet about it) is noticed by the phone itself.
        phone.Stored[ChatSession.CodesName] = id.ToString("N") + mark.Id.ToString("N") + "=000000000000000000000000000000:" + told.LastSeq;
        var page = Open(app, id);
        Wait(page, "The security code of Mark Member changed.");
        Assert.Single(page.FindAll(".code-changed"));

        // Said once: the phone now knows the new code. Unlinking the app removes what it remembered.
        Assert.Empty((await chat.OpenAsync(id, Ct)).CodeChanges);
        await app.Services.GetRequiredService<MobileSession>().ForgetAsync();
        Assert.False(phone.Stored.ContainsKey(ChatSession.CodesName));
    }

    [Fact]
    public async Task The_chat_password_is_set_entered_and_replaced()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, chat, _, mark, marks) = await ChatAppAsync(web);
        await using var _1 = app;
        using var _2 = marks;
        await marks.SetUpAsync();

        // The first time: choosing a chat password. Two that differ, and one too short, are refused.
        var page = app.Render<Chats>();
        Wait(page, "Set a chat password");
        Set(page, "#chat-pw", ChatPassword);
        Set(page, "#chat-pw2", "something else");
        await page.Find("form").SubmitAsync();
        Wait(page, "The two passwords are not the same.");
        Set(page, "#chat-pw", "short");
        Set(page, "#chat-pw2", "short");
        await page.Find("form").SubmitAsync();
        Wait(page, "Use at least 8 characters.");
        Set(page, "#chat-pw", ChatPassword);
        Set(page, "#chat-pw2", ChatPassword);
        await page.Find("form").SubmitAsync();
        Wait(page, "No chats yet.");
        Assert.True(chat.IsUnlocked);
        Assert.StartsWith(chat.Account!.Identity!.PublicKey + "|", phone.Stored[ChatSession.KeyName], StringComparison.Ordinal);

        // A direct chat, to have something to read.
        Click(page, "New chat");
        Wait(page, "Who do you want to write to?");
        Click(page, "Cancel");
        Click(page, "New chat");
        page.WaitForAssertion(() => page.FindAll("button.row").Single(b => b.TextContent.Contains("Mark Member", StringComparison.Ordinal)).Click());
        page.WaitForAssertion(() => Assert.Contains("/chat/", Address(app), StringComparison.Ordinal), TimeSpan.FromSeconds(20));
        var id = Assert.Single(await marks.Chat.ListAsync(Ct)).Id;
        await marks.SayAsync(id, "Hello Olivia");

        // Locked from the More page: the password is asked again; a wrong one is refused.
        var more = app.Render<More>();
        Click(more, "Lock chats");
        more.WaitForAssertion(() => Assert.False(phone.Stored.ContainsKey(ChatSession.KeyName)));
        Assert.False(chat.IsUnlocked);
        // A chat itself leads back to the list, where the password is asked.
        var locked = Open(app, id);
        WaitAt(app, locked, "/chat");
        page = app.Render<Chats>();
        Wait(page, "Enter your chat password");
        Set(page, "#chat-pw", "not it at all");
        await page.Find("form").SubmitAsync();
        Wait(page, "That is not your chat password.");
        Set(page, "#chat-pw", ChatPassword);
        await page.Find("form").SubmitAsync();
        Wait(page, "Mark Member");
        var view = Open(app, id);
        Wait(view, "Hello Olivia");

        // Changed on the More page: the current password is asked, the keys stay the same under the new one, and
        // this phone stays open.
        var keys = chat.Account!.Identity!;
        more = app.Render<More>();
        var change = more.Find("#chat-current").Closest("form")!;
        Set(more, "#chat-current", "not it at all");
        Set(more, "#chat-next", "a changed password");
        Set(more, "#chat-again", "something else");
        await change.SubmitAsync();
        Wait(more, "The two passwords are not the same.");
        Set(more, "#chat-next", "short");
        Set(more, "#chat-again", "short");
        await more.Find("#chat-current").Closest("form")!.SubmitAsync();
        Wait(more, "Use at least 8 characters.");
        Set(more, "#chat-next", "a changed password");
        Set(more, "#chat-again", "a changed password");
        await more.Find("#chat-current").Closest("form")!.SubmitAsync();
        Wait(more, "That is not your chat password.");
        Set(more, "#chat-current", ChatPassword);
        await more.Find("#chat-current").Closest("form")!.SubmitAsync();
        Wait(more, "Your chat password was changed.");
        Assert.True(chat.IsUnlocked);
        Assert.Equal(keys.PublicKey, chat.Account!.Identity!.PublicKey);
        Assert.Null(ChatCrypto.Unlock(chat.Account.Identity, ChatPassword));
        Assert.NotNull(ChatCrypto.Unlock(chat.Account.Identity, "a changed password"));
        Assert.Equal(["Hello Olivia"], await marks.ReadAsync(id));

        // Forgotten: a new password makes new keys. What was written cannot be read until Mark's phone hands over the key.
        // The chat page is left first, as on a phone: still open, it holds the chat's key and would hand it to the new keys itself.
        await app.DisposeComponentsAsync();
        await chat.LockAsync();
        page = app.Render<Chats>();
        Click(page, "I forgot my chat password");
        Wait(page, "Set a new chat password");
        Click(page, "Cancel");
        Click(page, "I forgot my chat password");
        Set(page, "#chat-pw", "a brand new password");
        Set(page, "#chat-pw2", "a brand new password");
        await page.Find("form").SubmitAsync();
        Wait(page, "Mark Member");
        view = Open(app, id);
        Wait(view, "You can read and write here once another member of this chat opens their chats.");
        Assert.Empty(view.FindAll("#chat-text"));
        Assert.Contains("set a new chat password", view.Markup, StringComparison.Ordinal);
        await marks.ShareAsync(id);
        Wait(view, "Hello Olivia");
        Assert.NotNull(view.Find("#chat-text"));

        // The app started again (the first one is no longer used): the key is still on the phone, nothing is asked.
        await marks.SayAsync(id, "One more");
        // The first app is closed first: two apps that keep asking with one phone's link would end that link.
        await app.DisposeAsync();
        var (again, _, restarted) = AppOn(web, phone);
        await using var _3 = again;
        var reopened = again.Render<Chats>();
        Wait(reopened, "Mark Member");
        Assert.Contains("tab-count", reopened.Markup, StringComparison.Ordinal);
        Assert.NotEqual(mark.Id, Assert.Single(await marks.Chat.ListAsync(Ct)).OtherUserId);

        // Signing out takes the chat key off the phone.
        await restarted.SignOutAsync(Ct);
        Assert.False(phone.Stored.ContainsKey(ChatSession.KeyName));
    }

    [Fact]
    public async Task Members_write_each_other_and_share_files()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, chat, owner, mark, marks) = await ChatAppAsync(web);
        await using var _1 = app;
        using var _2 = marks;
        await marks.SetUpAsync();
        await chat.StartAsync(Ct);
        await chat.SetUpAsync(ChatPassword, false, Ct);
        var people = (await chat.ChoicesAsync(Ct)).People;
        var id = await chat.CreateAsync("direct", null, [mark.Id], people, cancellationToken: Ct);

        var view = Open(app, id);
        Wait(view, "Messages and files are encrypted on your device.");
        Assert.Equal("Mark Member", view.Find("h1").TextContent);

        // Writing: nothing for an empty message; then Mark reads what was written, and the page shows his answer.
        await view.Find("form.composer").SubmitAsync();
        Set(view, "#chat-text", "Rehearsal at eight");
        await view.Find("form.composer").SubmitAsync();
        Wait(view, "Rehearsal at eight");
        Assert.Equal(string.Empty, view.Find("#chat-text").GetAttribute("value") ?? string.Empty);
        Assert.Equal(["Rehearsal at eight"], await marks.ReadAsync(id));
        await marks.SayAsync(id, "I will be there");
        Wait(view, "I will be there");
        Assert.Single(view.FindAll("li.mine"));
        Assert.Single(view.FindAll("li.theirs"));
        // Read while on screen: nothing unread stays.
        await UntilAsync(() => Task.FromResult(chat.Unread == 0));

        // A file: none chosen does nothing; a text file is listed and opens decrypted; a picture shows in the chat.
        Click(view, "Share a file");
        phone.File = new PickedFile("chords.txt", "text/plain", "Amazing grace in G"u8.ToArray());
        Set(view, "#chat-text", "The chords");
        Click(view, "Share a file");
        Wait(view, "chords.txt");
        Wait(view, "1 kB");
        Click(view, "Open");
        view.WaitForAssertion(() => Assert.Equal("Amazing grace in G"u8.ToArray(), Assert.Single(phone.Saved).Data), TimeSpan.FromSeconds(20));
        phone.File = new PickedFile("stage.png", "image/png", SmallPng);
        Click(view, "Share a file");
        view.WaitForAssertion(() => Assert.StartsWith("data:image/png;base64,", view.Find("img.chat-picture").GetAttribute("src"), StringComparison.Ordinal), TimeSpan.FromSeconds(20));
        // Too large for this portal: refused on the phone.
        phone.File = new PickedFile("film.mp4", "video/mp4", new byte[26 * 1024 * 1024]);
        Click(view, "Share a file");
        Wait(view, "This file is too large to share.");

        // Deleting one's own message, after asking.
        view.WaitForAssertion(() => view.FindAll("button.link").First(b => b.TextContent.Trim() == "Delete").Click());
        view.WaitForAssertion(() => view.FindAll("button.link").First(b => b.TextContent.Trim() == "Yes, delete").Click());
        Wait(view, "This message was deleted.");

        // A direct chat has members and security codes, and nothing to manage.
        Click(view, "About");
        Wait(view, "Security code: ");
        Assert.Contains("Olivia Owner (you)", view.Markup, StringComparison.Ordinal);
        Assert.Empty(view.FindAll("#chat-name"));
        Assert.DoesNotContain("Leave the group", view.Markup, StringComparison.Ordinal);
        Click(view, "About");
        Wait(view, "I will be there");

        // Many messages: the page starts with the latest and reads on back.
        for (var i = 0; i < ChatApi.PageSize + 5; i++)
        {
            await marks.SayAsync(id, $"Line {i}");
        }

        var busy = Open(app, id);
        Wait(busy, $"Line {ChatApi.PageSize + 4}");
        Assert.DoesNotContain("Rehearsal at eight", busy.Markup, StringComparison.Ordinal);
        Click(busy, "Earlier messages");
        Wait(busy, "Line 0");

        // A file the portal no longer has says so.
        Assert.Equal(owner.Id, chat.Me);
        var gone = new ChatAttachment(Guid.NewGuid(), "x", "text/plain", 1, "AA==", "AA==");
        Assert.Null(await chat.FileAsync(gone, Ct));

        // A chat that is not there shows why and a way back.
        var none = Open(app, Guid.NewGuid());
        none.WaitForAssertion(() => Assert.NotNull(none.Find(".alert-error")), TimeSpan.FromSeconds(20));
        Assert.Equal("chat", none.Find("a.btn").GetAttribute("href"));
    }

    [Fact]
    public async Task A_group_is_made_managed_and_left()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, _, chat, _, mark, marks) = await ChatAppAsync(web);
        await using var _1 = app;
        using var _2 = marks;
        await chat.StartAsync(Ct);
        await chat.SetUpAsync(ChatPassword, false, Ct);

        // A group for a service, straight from the schedule: the name and (with tasks) the members are filled in.
        var session = app.Services.GetRequiredService<MobileSession>();
        var schedule = await session.Client!.CreateScheduleAsync(new NewScheduleRequest(new DateOnly(2027, 3, 7), "Morning service"), Ct);
        app.Services.GetRequiredService<NavigationManager>().NavigateTo($"chat?service={schedule.Id}");
        var page = app.Render<Chats>();
        page.WaitForAssertion(() => Assert.Equal("Morning service", page.Find("#group-name").GetAttribute("value")), TimeSpan.FromSeconds(20));
        Assert.Equal(schedule.Id.ToString(), page.Find("#group-service").GetAttribute("value"));
        // Mark has no chat password yet: he is added all the same, and gets the key later.
        page.Find("fieldset input[type=checkbox]").Change(true);
        page.Find("fieldset input[type=checkbox]").Change(false);
        page.Find("fieldset input[type=checkbox]").Change(true);
        await page.Find("form").SubmitAsync();
        page.WaitForAssertion(() => Assert.Contains("/chat/", Address(app), StringComparison.Ordinal), TimeSpan.FromSeconds(20));
        var id = Assert.Single(await marks.Chat.ListAsync(Ct)).Id;

        // The list shows until when the group lives; asking for the service again opens its group.
        app.Services.GetRequiredService<NavigationManager>().NavigateTo("chat");
        var list = app.Render<Chats>();
        Wait(list, "Until ");
        Assert.Contains($"chat/{id}", list.Markup, StringComparison.Ordinal);

        // Mark sets his chat password: the open list hands him the group's key.
        await marks.SetUpAsync();
        Assert.Null(await marks.KeyAsync(id));
        await UntilAsync(async () => await marks.KeyAsync(id) is not null);
        list.Dispose();

        var view = Open(app, id);
        Wait(view, "Disappears on ");
        Wait(view, "You made the group Morning service.");
        Set(view, "#chat-text", "Welcome all");
        await view.Find("form.composer").SubmitAsync();
        Wait(view, "Welcome all");
        Assert.Equal(["Welcome all"], await marks.ReadAsync(id));
        await marks.SayAsync(id, "Thanks");
        Wait(view, "Thanks");
        Assert.Contains("chat-sender", view.Markup, StringComparison.Ordinal);

        // About: renaming, making Mark admin and taking it back, removing him (after asking) and adding him again.
        Click(view, "About");
        Wait(view, "Admin");
        Set(view, "#chat-name", "Sunday team");
        await view.Find("form").SubmitAsync();
        view.WaitForAssertion(() => Assert.Equal("Sunday team", view.Find("h1").TextContent), TimeSpan.FromSeconds(20));
        Click(view, "Make admin");
        Click(view, "No longer admin");
        Wait(view, "Make admin");
        Assert.Empty(view.FindAll("#chat-add"));
        Click(view, "Remove");
        Click(view, "Yes, remove");
        view.WaitForAssertion(() => Assert.NotNull(view.Find("#chat-add")), TimeSpan.FromSeconds(20));
        Assert.Empty(await marks.Chat.ListAsync(Ct));
        Assert.Equal(mark.Id.ToString(), view.Find("#chat-add").GetAttribute("value"));
        await view.FindAll("form")[^1].SubmitAsync();
        Wait(view, "Make admin");
        Assert.Single(await marks.Chat.ListAsync(Ct));

        // After someone left, the next message goes under a new key, which Mark (back in) can read.
        Click(view, "About");
        Set(view, "#chat-text", "A fresh start");
        await view.Find("form.composer").SubmitAsync();
        Wait(view, "A fresh start");
        Assert.Equal(2, (await marks.Chat.GetAsync(id, Ct)).KeyVersion);
        Assert.Contains("A fresh start", await marks.ReadAsync(id));
        Wait(view, "You named the group Sunday team.");
        Wait(view, "You removed Mark Member.");
        Wait(view, "You added Mark Member.");

        // Mark deletes the message of... no: Olivia, as admin, may delete Mark's message.
        Assert.Contains(view.FindAll("li.theirs button.link"), b => b.TextContent.Trim() == "Delete");

        // The schedule opens the group it has.
        app.Services.GetRequiredService<NavigationManager>().NavigateTo($"chat?service={schedule.Id}");
        var jump = app.Render<Chats>();
        WaitAt(app, jump, $"/chat/{id}");

        // Deleting the group (after asking) ends it for all.
        Click(view, "About");
        Click(view, "Delete the group for everyone");
        Click(view, "Yes, delete");
        WaitAt(app, view, "/chat");
        Assert.Empty(await marks.Chat.ListAsync(Ct));

        // A group that stays, made by hand; Mark, made admin by hand, removes Olivia: her open page goes back to the list.
        app.Services.GetRequiredService<NavigationManager>().NavigateTo("chat");
        page = app.Render<Chats>();
        Click(page, "New group");
        Set(page, "#group-name", " ");
        await page.Find("form").SubmitAsync();
        page.WaitForAssertion(() => Assert.NotNull(page.Find(".alert-error")), TimeSpan.FromSeconds(20));
        Set(page, "#group-name", "Band");
        page.Find("#group-service").Change(string.Empty);
        page.Find("fieldset input[type=checkbox]").Change(true);
        await page.Find("form").SubmitAsync();
        page.WaitForAssertion(() => Assert.Contains("/chat/", Address(app), StringComparison.Ordinal), TimeSpan.FromSeconds(20));
        var band = Assert.Single(await marks.Chat.ListAsync(Ct)).Id;
        var open = await chat.OpenAsync(band, Ct);
        await chat.SetAdminAsync(open, mark.Id, true, Ct);
        var bandView = Open(app, band);
        Wait(bandView, "You made the group Band.");
        // Olivia leaves: Mark stays as admin.
        Click(bandView, "About");
        Click(bandView, "Leave the group");
        Click(bandView, "Yes, leave");
        WaitAt(app, bandView, "/chat");
        // An earlier page of this test that still looks for news may already have gone to the list: the portal decides.
        await UntilAsync(async () => (await marks.Chat.GetAsync(band, Ct)).Members.Count == 1);
    }

    [Fact]
    public async Task The_menu_shows_at_once_and_counts_unread_chats_and_the_profile_has_a_name_and_photo()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, chat, owner, mark, marks) = await ChatAppAsync(web);
        await using var _1 = app;
        using var _2 = marks;

        await marks.SetUpAsync();
        await chat.StartAsync(Ct);
        await chat.SetUpAsync(ChatPassword, false, Ct);
        var id = await chat.CreateAsync("direct", null, [mark.Id], (await chat.ChoicesAsync(Ct)).People, cancellationToken: Ct);

        // The overview shows the organisation's logo once an owner set one.
        Assert.Empty(app.Render<Home>().FindAll("img.org-logo"));
        await WithAsync<OrganisationService, int>(web, async o =>
        {
            using var picture = new MemoryStream(SmallPng);
            return await o.SetLogoAsync(owner.Id, picture, Ct);
        });
        var home = app.Render<Home>();
        home.WaitForAssertion(() => Assert.StartsWith("data:image/png;base64,", home.Find("img.org-logo").GetAttribute("src"), StringComparison.Ordinal), TimeSpan.FromSeconds(20));

        // More: the name others see, and the photo. Notes moved here from the menu.
        var more = app.Render<More>();
        more.WaitForAssertion(() => Assert.Equal("Olivia Owner", more.Find("#my-name").GetAttribute("value")), TimeSpan.FromSeconds(20));
        Assert.Contains("href=\"notes\"", more.Markup, StringComparison.Ordinal);
        Assert.Equal("OO", more.Find("span.avatar").TextContent);
        Set(more, "#my-name", "Olivia O.");
        await more.Find("form").SubmitAsync();
        Wait(more, "Your name was saved.");
        Assert.Equal("Olivia O.", (await marks.Chat.ChoicesAsync(Ct)).People.Single(p => p.Id == owner.Id).Name);
        Set(more, "#my-name", " ");
        await more.Find("form").SubmitAsync();
        more.WaitForAssertion(() => Assert.NotNull(more.Find(".alert-error")), TimeSpan.FromSeconds(20));

        Click(more, "Choose a photo");
        Assert.Empty(more.FindAll("img.avatar"));
        phone.Photo = SmallPng;
        Click(more, "Choose a photo");
        Wait(more, "Your photo was saved.");
        more.WaitForAssertion(() => Assert.StartsWith("data:image/png;base64,", more.Find("img.avatar").GetAttribute("src"), StringComparison.Ordinal), TimeSpan.FromSeconds(20));
        Assert.Equal(SmallPng, (await marks.Chat.PhotoAsync(owner.Id, 1, Ct))!.Value.Data);
        phone.Photo = [1, 2, 3];
        Click(more, "Choose a photo");
        more.WaitForAssertion(() => Assert.NotNull(more.Find(".alert-error")), TimeSpan.FromSeconds(20));
        Click(more, "Remove photo");
        more.WaitForAssertion(() => Assert.Empty(more.FindAll("img.avatar")), TimeSpan.FromSeconds(20));

        // The app opened again (the first one is no longer used): the menu is drawn before any page read the stored
        // link, and still shows.
        var (again, _, fresh) = AppOn(web, phone);
        await using var _3 = again;
        Assert.False(fresh.IsLinked);
        var layout = again.Render<MainLayout>();
        layout.WaitForAssertion(() => Assert.NotNull(layout.Find("nav.tabs")), TimeSpan.FromSeconds(20));
        Assert.Equal(["", "schedules", "songs", "chat", "more"], layout.FindAll("a.tab").Select(a => a.GetAttribute("href")));
        Assert.Empty(layout.FindAll(".tab-count"));

        // An unread chat message shows on the Chat tab after moving through the app.
        await marks.SayAsync(id, "Are you there?");
        again.Services.GetRequiredService<NavigationManager>().NavigateTo("songs");
        layout.WaitForAssertion(() => Assert.StartsWith("1", layout.Find(".tab-count").TextContent, StringComparison.Ordinal), TimeSpan.FromSeconds(20));

        // Signing out takes the menu away.
        await fresh.SignOutAsync(Ct);
        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll("nav.tabs")), TimeSpan.FromSeconds(20));
    }
}
