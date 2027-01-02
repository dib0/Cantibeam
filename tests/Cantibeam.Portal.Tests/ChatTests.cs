using System.Text;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Chat;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Tests;

/// <summary>
/// One member's device in a test: it holds the private key and does what the chat page or the app does, against the
/// chat service. The service itself only ever sees what a device encrypted.
/// </summary>
internal sealed class ChatDevice(ChatService chat, PortalUser user)
{
    public const string Password = "our little secret";

    public Guid Id => user.Id;

    public byte[] PrivateKey { get; private set; } = [];

    public string PublicKey { get; private set; } = string.Empty;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async Task<ChatDevice> SetUpAsync(string password = Password, bool replace = false)
    {
        var made = ChatCrypto.CreateIdentity(password, ChatApi.MinIterations);
        var i = made.Identity;
        await chat.SetIdentityAsync(Id, new SetIdentityRequest(i.PublicKey, i.WrappedPrivateKey, i.Salt, i.Iterations, replace), Ct);
        PrivateKey = made.PrivateKey;
        PublicKey = i.PublicKey;
        return this;
    }

    /// <summary>The key of a chat in a version (the current one by default); null when this device was given none.</summary>
    public byte[]? KeyOf(ChatConversationDetailDto detail, int? version = null) =>
        detail.Keys.SingleOrDefault(k => k.Version == (version ?? detail.KeyVersion)) is { } key
            ? ChatCrypto.UnwrapKey(key.Envelope, PrivateKey, detail.Summary.Id, key.Version)
            : null;

    public async Task<ChatConversationDetailDto> GroupAsync(string name, IEnumerable<ChatDevice> others, Guid? scheduleId = null)
    {
        var id = Guid.NewGuid();
        var key = ChatCrypto.NewConversationKey();
        var members = others.Prepend(this).ToList();
        return await chat.CreateAsync(Id, new NewConversationRequest(id, "group", name, [.. members.Select(m => m.Id)],
            members.Where(m => m.PublicKey.Length > 0).ToDictionary(m => m.Id, m => ChatCrypto.WrapKey(key, m.PublicKey, id, 1)), scheduleId), Ct);
    }

    public async Task<ChatConversationDetailDto> DirectAsync(ChatDevice other)
    {
        var id = Guid.NewGuid();
        var key = ChatCrypto.NewConversationKey();
        return await chat.CreateAsync(Id, new NewConversationRequest(id, "direct", null, [other.Id],
            new[] { this, other }.ToDictionary(m => m.Id, m => ChatCrypto.WrapKey(key, m.PublicKey, id, 1))), Ct);
    }

    public async Task<ChatMessageDto> SayAsync(Guid conversationId, string text, ChatAttachment? file = null)
    {
        var detail = await chat.GetAsync(Id, conversationId, Ct);
        var body = ChatCrypto.Encrypt(KeyOf(detail)!, conversationId, detail.KeyVersion, Id, new ChatContent(text, file));
        return await chat.SendAsync(Id, conversationId, new NewChatMessageRequest(Guid.NewGuid(), detail.KeyVersion, body, file?.Id), Ct);
    }

    /// <summary>What this device can read of a chat: the text of each message, or null where it has no key.</summary>
    public async Task<List<string?>> ReadAsync(Guid conversationId)
    {
        var detail = await chat.GetAsync(Id, conversationId, Ct);
        var messages = await chat.MessagesAsync(Id, conversationId, null, null, Ct);
        return [.. messages.Messages.Where(m => m.Kind == "text" && !m.Deleted)
            .Select(m => KeyOf(detail, m.KeyVersion) is { } key ? ChatCrypto.Decrypt(key, conversationId, m)?.Text : null)];
    }

    /// <summary>Makes a new key after someone left, for every member who has chat keys.</summary>
    public async Task<ChatConversationDetailDto> RekeyAsync(Guid conversationId)
    {
        var detail = await chat.GetAsync(Id, conversationId, Ct);
        var key = ChatCrypto.NewConversationKey();
        var version = detail.KeyVersion + 1;
        return await chat.PutKeysAsync(Id, conversationId, new ChatKeysRequest(version,
            detail.Members.Where(m => m.PublicKey is not null).ToDictionary(m => m.UserId, m => ChatCrypto.WrapKey(key, m.PublicKey!, conversationId, version))), Ct);
    }

    /// <summary>Gives the chat's current key to the members who have chat keys but not this key yet.</summary>
    public async Task<ChatConversationDetailDto> ShareKeyAsync(Guid conversationId)
    {
        var detail = await chat.GetAsync(Id, conversationId, Ct);
        var key = KeyOf(detail)!;
        return await chat.PutKeysAsync(Id, conversationId, new ChatKeysRequest(detail.KeyVersion,
            detail.Members.Where(m => !m.HasKey && m.PublicKey is not null)
                .ToDictionary(m => m.UserId, m => ChatCrypto.WrapKey(key, m.PublicKey!, conversationId, detail.KeyVersion))), Ct);
    }
}

/// <summary>The chat: keys, groups, two members, messages, files, photos and what is cleaned up.</summary>
public sealed class ChatTests
{
    // 65 bytes that start like a public key, but name no point on the curve.
    private static readonly string OffCurve = Convert.ToBase64String([4, .. Enumerable.Repeat((byte)1, 64)]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private static async Task<(PortalFixture Portal, ChatService Chat, ChatDevice Olivia, ChatDevice Mark, ChatDevice Nora)> StartAsync(Action<Dictionary<string, string?>>? configure = null)
    {
        var portal = await PortalFixture.CreateAsync(configure);
        var owner = await portal.RegisterAsync();
        var mark = await portal.AddMemberAsync(owner);
        var nora = await portal.AddMemberAsync(owner, "nora@example.org", "Nora Newcomer");
        var chat = portal.Get<ChatService>();
        return (portal, chat, await new ChatDevice(chat, owner).SetUpAsync(), await new ChatDevice(chat, mark).SetUpAsync(), new ChatDevice(chat, nora));
    }

    private static async Task<PortalErrorKind> RefusedAsync(Func<Task> action) => (await Assert.ThrowsAsync<PortalException>(action)).Kind;

    [Fact]
    public async Task Two_devices_that_give_a_waiting_member_the_key_at_the_same_moment_both_succeed()
    {
        var (portal, chat, olivia, mark, nora) = await StartAsync();
        await using var _ = portal;
        var groups = new List<ChatConversationDetailDto>();
        for (var i = 0; i < 12; i++)
        {
            groups.Add(await olivia.GroupAsync("Band " + i, [mark, nora]));
        }

        // Nora sets her chat password, and two devices that are open see her waiting in every group.
        await nora.SetUpAsync();
        foreach (var group in groups)
        {
            var id = group.Summary.Id;
            var key = olivia.KeyOf(group)!;
            ChatKeysRequest Request() => new(1, new Dictionary<Guid, string> { [nora.Id] = ChatCrypto.WrapKey(key, nora.PublicKey, id, 1) });
            var all = Task.WhenAll(
                Task.Run(() => chat.PutKeysAsync(olivia.Id, id, Request(), Ct), Ct),
                Task.Run(() => chat.PutKeysAsync(mark.Id, id, Request(), Ct), Ct),
                Task.Run(() => chat.PutKeysAsync(olivia.Id, id, Request(), Ct), Ct),
                Task.Run(() => chat.PutKeysAsync(mark.Id, id, Request(), Ct), Ct));
            // The one that comes second waits a moment before it looks again; the test's clock only moves by hand.
            while (!all.IsCompleted)
            {
                portal.Clock.Advance(TimeSpan.FromMilliseconds(100));
                await Task.Delay(5, Ct);
            }

            var answers = await all;
            Assert.All(answers, a => Assert.All(a.Members, m => Assert.True(m.HasKey)));
            Assert.Equal(key, nora.KeyOf(await chat.GetAsync(nora.Id, id, Ct)));
        }
    }

    [Fact]
    public async Task Chat_keys_open_only_with_the_chat_password_and_can_be_changed_or_replaced()
    {
        var (portal, chat, olivia, mark, _) = await StartAsync();
        await using var _ = portal;

        var account = await chat.AccountAsync(olivia.Id, Ct);
        Assert.Equal("Olivia Owner", account.Name);
        Assert.Equal(1, account.Identity!.Version);
        Assert.Equal(olivia.PrivateKey, ChatCrypto.Unlock(account.Identity, ChatDevice.Password));
        Assert.Null(ChatCrypto.Unlock(account.Identity, "not the password"));
        Assert.Null(ChatCrypto.Unlock(account.Identity with { Salt = "?" }, ChatDevice.Password));
        Assert.Matches(@"^(\d{5} ){5}\d{5}$", ChatCrypto.SecurityCode(olivia.PublicKey));
        Assert.NotEqual(ChatCrypto.SecurityCode(olivia.PublicKey), ChatCrypto.SecurityCode(mark.PublicKey));

        // A new chat password: the same key pair, wrapped again. Chats stay readable.
        var group = await olivia.GroupAsync("Band", [mark]);
        await olivia.SayAsync(group.Summary.Id, "Rehearsal at eight");
        var again = ChatCrypto.Wrap(olivia.PrivateKey, olivia.PublicKey, "a new password", ChatApi.MinIterations);
        account = await chat.SetIdentityAsync(olivia.Id, new SetIdentityRequest(again.PublicKey, again.WrappedPrivateKey, again.Salt, again.Iterations), Ct);
        Assert.Equal(1, account.Identity!.Version);
        Assert.Equal(olivia.PrivateKey, ChatCrypto.Unlock(account.Identity, "a new password"));
        Assert.Equal(["Rehearsal at eight"], await olivia.ReadAsync(group.Summary.Id));

        // A second device cannot put other keys over them by accident; a forgotten password is replaced on purpose.
        Assert.Equal(PortalErrorKind.Conflict, await RefusedAsync(() => new ChatDevice(chat, portalUser(olivia)).SetUpAsync()));
        await olivia.SetUpAsync("forgot the old one", replace: true);
        account = await chat.AccountAsync(olivia.Id, Ct);
        Assert.Equal(2, account.Identity!.Version);
        var detail = await chat.GetAsync(olivia.Id, group.Summary.Id, Ct);
        Assert.Empty(detail.Keys);
        Assert.False(detail.Members.Single(m => m.UserId == olivia.Id).HasKey);
        Assert.Equal([null], await olivia.ReadAsync(group.Summary.Id));
        Assert.Contains((await chat.MessagesAsync(mark.Id, group.Summary.Id, null, null, Ct)).Messages, m => m.Event == ChatApi.Events.NewKeys && m.Subject == "Olivia Owner");

        // Another member's device gives the key again, and everything is readable once more.
        await mark.ShareKeyAsync(group.Summary.Id);
        Assert.Equal(["Rehearsal at eight"], await olivia.ReadAsync(group.Summary.Id));

        // Keys that are no keys are refused.
        var good = ChatCrypto.CreateIdentity("x", ChatApi.MinIterations).Identity;
        foreach (var bad in new[]
                 {
                     new SetIdentityRequest("AAAA", good.WrappedPrivateKey, good.Salt, good.Iterations, true),
                     new SetIdentityRequest(Convert.ToBase64String(new byte[65]), good.WrappedPrivateKey, good.Salt, good.Iterations, true),
                     new SetIdentityRequest(OffCurve, good.WrappedPrivateKey, good.Salt, good.Iterations, true),
                     new SetIdentityRequest(good.PublicKey, "not base64!", good.Salt, good.Iterations, true),
                     new SetIdentityRequest(good.PublicKey, good.WrappedPrivateKey, string.Empty, good.Iterations, true),
                     new SetIdentityRequest(good.PublicKey, good.WrappedPrivateKey, good.Salt, 1000, true),
                 })
        {
            Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.SetIdentityAsync(olivia.Id, bad, Ct)));
        }

        // A key that looks like one but is no point on the curve: a device that meets it leaves that member out
        // instead of failing, so the chat goes on for the others.
        Assert.True(ChatCrypto.IsPublicKey(good.PublicKey));
        Assert.False(ChatCrypto.IsPublicKey(OffCurve));
        Assert.False(ChatCrypto.IsPublicKey(null));
        Assert.Null(ChatCrypto.TryWrapKey(ChatCrypto.NewConversationKey(), OffCurve, Guid.NewGuid(), 1));
        Assert.Null(ChatCrypto.TryWrapKey(ChatCrypto.NewConversationKey(), null, Guid.NewGuid(), 1));
        Assert.NotNull(ChatCrypto.TryWrapKey(ChatCrypto.NewConversationKey(), good.PublicKey, Guid.NewGuid(), 1));

        PortalUser portalUser(ChatDevice device) => new() { Id = device.Id };
    }

    [Fact]
    public async Task A_group_is_run_by_its_admins_and_only_its_members_read_it()
    {
        var (portal, chat, olivia, mark, nora) = await StartAsync();
        await using var _ = portal;

        var group = await olivia.GroupAsync("  Worship team ", [mark, nora]);
        var id = group.Summary.Id;
        Assert.Equal("Worship team", group.Summary.Name);
        Assert.Equal("group", group.Summary.Kind);
        Assert.True(group.IsAdmin);
        Assert.Equal(3, group.Members.Count);
        Assert.Equal([olivia.Id], group.Members.Where(m => m.IsAdmin).Select(m => m.UserId));
        // Nora has not set a chat password yet: no key for her.
        Assert.False(group.Members.Single(m => m.UserId == nora.Id).HasKey);
        Assert.Null(group.Members.Single(m => m.UserId == nora.Id).PublicKey);

        await olivia.SayAsync(id, "Welcome all");
        await mark.SayAsync(id, "Thanks!");
        Assert.Equal(["Welcome all", "Thanks!"], await mark.ReadAsync(id));

        // The portal holds no word of it.
        await using (var db = portal.Portal.For((await portal.Portal.OrganisationOfAsync(olivia.Id, Ct))))
        {
            var stored = await db.ChatMessages.AsNoTracking().Where(m => m.Kind == ChatMessageKind.Text).ToListAsync(Ct);
            Assert.Equal(2, stored.Count);
            Assert.All(stored, m => Assert.DoesNotContain("Welcome", Encoding.UTF8.GetString(Convert.FromBase64String(m.Body)), StringComparison.Ordinal));
        }

        // Unread counts, and reading.
        var marks = await chat.ListAsync(mark.Id, Ct);
        Assert.Equal(0, Assert.Single(marks).Unread);
        var noras = Assert.Single(await chat.ListAsync(nora.Id, Ct));
        Assert.Equal(3, noras.Unread);
        Assert.Equal(3, await chat.UnreadAsync(nora.Id, Ct));
        await chat.MarkReadAsync(nora.Id, id, 99, Ct);
        Assert.Equal(0, await chat.UnreadAsync(nora.Id, Ct));
        await chat.MarkReadAsync(nora.Id, id, 1, Ct);
        Assert.Equal(0, await chat.UnreadAsync(nora.Id, Ct));

        // Nora sets her chat password; a member's device then gives her the key and she reads what came before.
        await nora.SetUpAsync();
        Assert.Equal([null, null], await nora.ReadAsync(id));
        var shared = await mark.ShareKeyAsync(id);
        Assert.All(shared.Members, m => Assert.True(m.HasKey));
        Assert.Equal(["Welcome all", "Thanks!"], await nora.ReadAsync(id));
        // A key someone already has is never put aside by another.
        await chat.PutKeysAsync(nora.Id, id, new ChatKeysRequest(1, new Dictionary<Guid, string> { [mark.Id] = ChatCrypto.WrapKey(new byte[32], mark.PublicKey, id, 1) }), Ct);
        Assert.Equal(["Welcome all", "Thanks!"], await mark.ReadAsync(id));

        // Only admins manage the group.
        Assert.Equal(PortalErrorKind.Forbidden, await RefusedAsync(() => chat.RenameAsync(mark.Id, id, "Mine", Ct)));
        Assert.Equal(PortalErrorKind.Forbidden, await RefusedAsync(() => chat.RemoveMemberAsync(mark.Id, id, nora.Id, Ct)));
        Assert.Equal(PortalErrorKind.Forbidden, await RefusedAsync(() => chat.SetAdminAsync(mark.Id, id, mark.Id, true, Ct)));
        Assert.Equal(PortalErrorKind.Forbidden, await RefusedAsync(() => chat.DeleteAsync(mark.Id, id, Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.RenameAsync(olivia.Id, id, " ", Ct)));
        Assert.Equal("Band", (await chat.RenameAsync(olivia.Id, id, "Band", Ct)).Summary.Name);
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.SetAdminAsync(olivia.Id, id, olivia.Id, false, Ct)));
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => chat.SetAdminAsync(olivia.Id, id, Guid.NewGuid(), true, Ct)));
        var promoted = await chat.SetAdminAsync(olivia.Id, id, mark.Id, true, Ct);
        Assert.Equal(2, promoted.Members.Count(m => m.IsAdmin));
        Assert.True((await chat.GetAsync(mark.Id, id, Ct)).IsAdmin);

        // Mark removes Nora: the chat gets a new key before anyone writes, and Nora reads nothing that follows.
        Assert.True(await chat.RemoveMemberAsync(mark.Id, id, nora.Id, Ct));
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => chat.RemoveMemberAsync(mark.Id, id, nora.Id, Ct)));
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => chat.GetAsync(nora.Id, id, Ct)));
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => chat.MessagesAsync(nora.Id, id, null, null, Ct)));
        Assert.Empty(await chat.ListAsync(nora.Id, Ct));
        Assert.True((await chat.GetAsync(mark.Id, id, Ct)).NeedsRekey);
        Assert.Equal(PortalErrorKind.Conflict, await RefusedAsync(() => mark.SayAsync(id, "Too early")));
        Assert.Equal(PortalErrorKind.Conflict, await RefusedAsync(() => chat.PutKeysAsync(mark.Id, id, new ChatKeysRequest(5, new Dictionary<Guid, string>()), Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.PutKeysAsync(mark.Id, id, new ChatKeysRequest(2, new Dictionary<Guid, string>()), Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.PutKeysAsync(mark.Id, id, new ChatKeysRequest(2, new Dictionary<Guid, string> { [mark.Id] = "AAAA" }), Ct)));
        var rekeyed = await mark.RekeyAsync(id);
        Assert.Equal(2, rekeyed.KeyVersion);
        Assert.False(rekeyed.NeedsRekey);
        Assert.Equal(2, rekeyed.Keys.Count);
        await mark.SayAsync(id, "Just us now");
        Assert.Equal(["Welcome all", "Thanks!", "Just us now"], await olivia.ReadAsync(id));
        // A message made with the old key is refused.
        var old = ChatCrypto.Encrypt(mark.KeyOf(rekeyed, 1)!, id, 1, mark.Id, new ChatContent("stale"));
        Assert.Equal(PortalErrorKind.Conflict, await RefusedAsync(() => chat.SendAsync(mark.Id, id, new NewChatMessageRequest(Guid.NewGuid(), 1, old), Ct)));

        // Added again, with the key in the same step.
        var current = mark.KeyOf(rekeyed)!;
        var back = await chat.AddMemberAsync(mark.Id, id, new AddChatMemberRequest(nora.Id, ChatCrypto.WrapKey(current, nora.PublicKey, id, 2)), Ct);
        Assert.True(back.Members.Single(m => m.UserId == nora.Id).HasKey);
        Assert.Equal(3, (await chat.AddMemberAsync(mark.Id, id, new AddChatMemberRequest(nora.Id), Ct)).Members.Count);
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => chat.AddMemberAsync(mark.Id, id, new AddChatMemberRequest(Guid.NewGuid()), Ct)));
        // She reads from the key she was given on; the older key is not hers.
        Assert.Equal([null, null, "Just us now"], await nora.ReadAsync(id));
        // Only the line that says she was added is new to her.
        Assert.Equal(1, Assert.Single(await chat.ListAsync(nora.Id, Ct)).Unread);

        // The lines the portal adds itself name what happened, never what was said.
        var lines = (await chat.MessagesAsync(olivia.Id, id, null, null, Ct)).Messages.Where(m => m.Kind == "system").Select(m => $"{m.Event}:{m.Subject}:{m.SenderName}").ToList();
        Assert.Equal(["created:Worship team:Olivia Owner", "renamed:Band:Olivia Owner", "removed:Nora Newcomer:Mark Member", "added:Nora Newcomer:Mark Member"], lines);

        // Deleting the group removes it for everyone.
        await chat.DeleteAsync(olivia.Id, id, Ct);
        Assert.Empty(await chat.ListAsync(mark.Id, Ct));
        await using (var db = portal.Portal.For(await portal.Portal.OrganisationOfAsync(olivia.Id, Ct)))
        {
            Assert.Equal(0, await db.ChatMessages.CountAsync(Ct) + await db.ChatKeys.CountAsync(Ct) + await db.ChatMembers.CountAsync(Ct));
        }
    }

    [Fact]
    public async Task Leaving_passes_the_group_on_and_the_last_one_out_deletes_it()
    {
        var (portal, chat, olivia, mark, nora) = await StartAsync();
        await using var _ = portal;
        await nora.SetUpAsync();
        var id = (await olivia.GroupAsync("Sound", [mark, nora])).Summary.Id;

        // The only admin leaves: the longest-standing member takes over.
        Assert.True(await chat.RemoveMemberAsync(olivia.Id, id, olivia.Id, Ct));
        var detail = await chat.GetAsync(mark.Id, id, Ct);
        Assert.Single(detail.Members, m => m.IsAdmin);
        Assert.True(detail.NeedsRekey);
        Assert.Contains((await chat.MessagesAsync(mark.Id, id, null, null, Ct)).Messages, m => m.Event == ChatApi.Events.Left && m.Subject == "Olivia Owner");

        var admin = detail.Members.Single(m => m.IsAdmin).UserId;
        var other = admin == mark.Id ? nora.Id : mark.Id;
        Assert.True(await chat.RemoveMemberAsync(other, id, other, Ct));
        Assert.False(await chat.RemoveMemberAsync(admin, id, admin, Ct));
        await using var db = portal.Portal.For(await portal.Portal.OrganisationOfAsync(mark.Id, Ct));
        Assert.Equal(0, await db.ChatConversations.CountAsync(Ct) + await db.ChatMessages.CountAsync(Ct));
    }

    [Fact]
    public async Task Two_members_have_one_chat_together()
    {
        var (portal, chat, olivia, mark, nora) = await StartAsync();
        await using var _ = portal;

        var direct = await olivia.DirectAsync(mark);
        var id = direct.Summary.Id;
        Assert.Equal("direct", direct.Summary.Kind);
        Assert.Equal("Mark Member", direct.Summary.Name);
        Assert.Equal(mark.Id, direct.Summary.OtherUserId);
        Assert.False(direct.IsAdmin);
        await olivia.SayAsync(id, "Can you play Sunday?");

        // Mark starting one with Olivia gets the same chat, with the key it already has.
        var same = await mark.DirectAsync(olivia);
        Assert.Equal(id, same.Summary.Id);
        Assert.Equal("Olivia Owner", same.Summary.Name);
        Assert.Equal(["Can you play Sunday?"], await mark.ReadAsync(id));
        Assert.Equal(1, Assert.Single(await chat.ListAsync(mark.Id, Ct)).Unread);

        // It has no admins, members cannot be added or taken out, and it cannot be deleted or renamed.
        Assert.Equal(PortalErrorKind.Forbidden, await RefusedAsync(() => chat.AddMemberAsync(olivia.Id, id, new AddChatMemberRequest(nora.Id), Ct)));
        Assert.Equal(PortalErrorKind.Forbidden, await RefusedAsync(() => chat.RemoveMemberAsync(olivia.Id, id, olivia.Id, Ct)));
        Assert.Equal(PortalErrorKind.Forbidden, await RefusedAsync(() => chat.DeleteAsync(olivia.Id, id, Ct)));
        Assert.Equal(PortalErrorKind.Forbidden, await RefusedAsync(() => chat.RenameAsync(olivia.Id, id, "x", Ct)));
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => chat.GetAsync(nora.Id, id, Ct)));

        // What cannot be started.
        var key = new Dictionary<Guid, string>();
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.CreateAsync(olivia.Id, new NewConversationRequest(Guid.NewGuid(), "direct", null, [olivia.Id], key), Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.CreateAsync(olivia.Id, new NewConversationRequest(Guid.NewGuid(), "direct", null, [mark.Id, nora.Id], key), Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.CreateAsync(olivia.Id, new NewConversationRequest(Guid.NewGuid(), "channel", "x", [mark.Id], key), Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.CreateAsync(olivia.Id, new NewConversationRequest(Guid.NewGuid(), "group", " ", [mark.Id], key), Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.CreateAsync(olivia.Id, new NewConversationRequest(Guid.Empty, "group", "x", [mark.Id], key), Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.CreateAsync(olivia.Id, new NewConversationRequest(id, "group", "x", [mark.Id], key), Ct)));
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => chat.CreateAsync(olivia.Id, new NewConversationRequest(Guid.NewGuid(), "group", "x", [Guid.NewGuid()], key), Ct)));
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => chat.CreateAsync(olivia.Id, new NewConversationRequest(Guid.NewGuid(), "group", "x", [mark.Id], key, Guid.NewGuid()), Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.CreateAsync(olivia.Id,
            new NewConversationRequest(Guid.NewGuid(), "group", "x", [.. Enumerable.Range(0, ChatApi.MaxMembers).Select(_ => Guid.NewGuid())], key), Ct)));

        // Another organisation sees none of it, and cannot be written to.
        var stranger = await portal.RegisterAsync("other@example.org", "Other church");
        var theirs = await new ChatDevice(chat, stranger).SetUpAsync();
        Assert.Empty(await chat.ListAsync(theirs.Id, Ct));
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => chat.GetAsync(theirs.Id, id, Ct)));
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => theirs.DirectAsync(mark)));
        Assert.DoesNotContain((await chat.ChoicesAsync(theirs.Id, Ct)).People, p => p.Id == mark.Id);
        Assert.Null(await chat.PhotoAsync(theirs.Id, mark.Id, Ct));
    }

    [Fact]
    public async Task Messages_come_in_pages_are_sent_once_and_can_be_deleted()
    {
        var (portal, chat, olivia, mark, _) = await StartAsync();
        await using var __ = portal;
        var detail = await olivia.GroupAsync("Tech", [mark]);
        var id = detail.Summary.Id;
        var key = olivia.KeyOf(detail)!;
        for (var i = 1; i <= ChatApi.PageSize + 5; i++)
        {
            await olivia.SayAsync(id, "Message " + i);
        }

        // The newest page, then the ones before it, then what came after a number.
        var newest = await chat.MessagesAsync(mark.Id, id, null, null, Ct);
        Assert.Equal(ChatApi.PageSize, newest.Messages.Count);
        Assert.True(newest.HasEarlier);
        Assert.Equal(ChatApi.PageSize + 6, newest.LastSeq);
        Assert.Equal("Message 55", ChatCrypto.Decrypt(key, id, newest.Messages[^1])!.Text);
        var earlier = await chat.MessagesAsync(mark.Id, id, null, newest.Messages[0].Seq, Ct);
        Assert.Equal(6, earlier.Messages.Count);
        Assert.False(earlier.HasEarlier);
        Assert.Equal("system", earlier.Messages[0].Kind);
        var after = await chat.MessagesAsync(mark.Id, id, newest.LastSeq - 2, null, Ct);
        Assert.Equal(["Message 54", "Message 55"], after.Messages.Select(m => ChatCrypto.Decrypt(key, id, m)!.Text));
        Assert.Empty((await chat.MessagesAsync(mark.Id, id, newest.LastSeq, null, Ct)).Messages);

        // The same message twice (a lost answer) arrives once; someone else's id is not theirs to use.
        var request = new NewChatMessageRequest(Guid.NewGuid(), 1, ChatCrypto.Encrypt(key, id, 1, mark.Id, new ChatContent("Once")));
        var first = await chat.SendAsync(mark.Id, id, request, Ct);
        Assert.Equal(first.Seq, (await chat.SendAsync(mark.Id, id, request, Ct)).Seq);
        Assert.Equal(PortalErrorKind.Forbidden, await RefusedAsync(() => chat.SendAsync(olivia.Id, id, request, Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.SendAsync(mark.Id, id, request with { Id = Guid.NewGuid(), Body = "short" }, Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.SendAsync(mark.Id, id, request with { Id = Guid.Empty }, Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.SendAsync(mark.Id, id, request with { Id = Guid.NewGuid(), Body = new string('A', ChatMessage.MaxBodyLength + 4) }, Ct)));

        // What was changed on the way, or is read as someone else's, does not open.
        Assert.Null(ChatCrypto.Decrypt(key, id, first with { SenderId = olivia.Id }));
        Assert.Null(ChatCrypto.Decrypt(key, Guid.NewGuid(), first));
        Assert.Null(ChatCrypto.Decrypt(key, id, first with { Body = "####" }));
        Assert.Null(ChatCrypto.Decrypt(new byte[32], id, first));
        Assert.Null(ChatCrypto.Decrypt(key, id, first with { SenderId = null }));
        Assert.Null(ChatCrypto.UnwrapKey("AAAA", mark.PrivateKey, id, 1));
        Assert.Null(ChatCrypto.UnwrapKey("!", mark.PrivateKey, id, 1));
        Assert.Null(ChatCrypto.UnwrapKey(detail.Keys[0].Envelope, mark.PrivateKey, id, 1));
        Assert.Null(ChatCrypto.UnwrapKey(detail.Keys[0].Envelope, olivia.PrivateKey, id, 2));

        // The writer deletes a message, and an admin may delete anyone's; a plain member only their own.
        Assert.Equal(PortalErrorKind.Forbidden, await RefusedAsync(() => chat.DeleteMessageAsync(mark.Id, newest.Messages[^1].Id, Ct)));
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => chat.DeleteMessageAsync(mark.Id, Guid.NewGuid(), Ct)));
        await chat.DeleteMessageAsync(mark.Id, first.Id, Ct);
        await chat.DeleteMessageAsync(olivia.Id, newest.Messages[^1].Id, Ct);
        var now = await chat.MessagesAsync(olivia.Id, id, null, null, Ct);
        Assert.Equal(2, now.Messages.Count(m => m.Deleted && m.Body.Length == 0));
        Assert.Equal(2, now.Deleted.Count);
        portal.Clock.Advance(ChatService.DeletedNoticeTime + TimeSpan.FromMinutes(1));
        Assert.Empty((await chat.MessagesAsync(olivia.Id, id, now.LastSeq, null, Ct)).Deleted);
    }

    [Fact]
    public async Task Shared_files_are_stored_as_the_device_encrypted_them()
    {
        var (portal, chat, olivia, mark, nora) = await StartAsync(s => s["Portal:MaxChatFileMegabytes"] = "1");
        await using var _ = portal;
        var id = (await olivia.GroupAsync("Files", [mark])).Summary.Id;
        var sheet = Encoding.UTF8.GetBytes("Amazing grace, chords in G");

        var (cipher, key, iv) = ChatCrypto.EncryptFile(sheet);
        Assert.DoesNotContain("Amazing", Encoding.UTF8.GetString(cipher), StringComparison.Ordinal);
        var stored = await chat.AddFileAsync(olivia.Id, id, new MemoryStream(cipher), Ct);
        Assert.Equal(cipher.Length, stored.Size);
        var message = await olivia.SayAsync(id, "The chords", new ChatAttachment(stored.Id, "grace.txt", "text/plain", sheet.Length, key, iv));
        Assert.Equal(stored.Id, message.FileId);

        // Mark reads the message, fetches the file and opens it with the key from the message.
        var detail = await chat.GetAsync(mark.Id, id, Ct);
        var received = ChatCrypto.Decrypt(mark.KeyOf(detail)!, id, (await chat.MessagesAsync(mark.Id, id, null, null, Ct)).Messages[^1])!;
        Assert.Equal("grace.txt", received.File!.Name);
        await using (var content = (await chat.OpenFileAsync(mark.Id, received.File.Id, Ct))!)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, Ct);
            Assert.Equal(sheet, ChatCrypto.DecryptFile(buffer.ToArray(), received.File.Key, received.File.Iv));
            Assert.Null(ChatCrypto.DecryptFile(buffer.ToArray(), Convert.ToBase64String(new byte[32]), received.File.Iv));
            Assert.Null(ChatCrypto.DecryptFile(buffer.ToArray(), "?", received.File.Iv));
        }

        // Not for someone outside the chat; a file belongs to one message of its uploader.
        await nora.SetUpAsync();
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => chat.OpenFileAsync(nora.Id, stored.Id, Ct)));
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => chat.AddFileAsync(nora.Id, id, new MemoryStream(cipher), Ct)));
        Assert.Null(await chat.OpenFileAsync(mark.Id, Guid.NewGuid(), Ct));
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => olivia.SayAsync(id, "Again", new ChatAttachment(stored.Id, "x", "y", 1, key, iv))));
        var marks = await chat.AddFileAsync(mark.Id, id, new MemoryStream(cipher), Ct);
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => olivia.SayAsync(id, "Not mine", new ChatAttachment(marks.Id, "x", "y", 1, key, iv))));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.AddFileAsync(mark.Id, id, new MemoryStream(), Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.AddFileAsync(mark.Id, id, new MemoryStream(new byte[2 * 1024 * 1024]), Ct)));

        // A file never sent goes after a day; a sent one when the portal's time for files is over. Its message stays.
        var files = Path.Combine(portal.DataDirectory, "organisations");
        Assert.Equal(2, Directory.EnumerateFiles(files, "*.bin", SearchOption.AllDirectories).Count());
        Assert.Equal(0, await chat.PurgeFilesAsync(Ct));
        portal.Clock.Advance(ChatService.UnsentFileLifetime + TimeSpan.FromHours(1));
        Assert.Equal(1, await chat.PurgeFilesAsync(Ct));
        Assert.Null(await chat.OpenFileAsync(mark.Id, marks.Id, Ct));
        portal.Clock.Advance(TimeSpan.FromDays(90));
        Assert.Equal(1, await chat.PurgeFilesAsync(Ct));
        Assert.Null(await chat.OpenFileAsync(mark.Id, stored.Id, Ct));
        Assert.Empty(Directory.EnumerateFiles(files, "*.bin", SearchOption.AllDirectories));
        Assert.Equal(["The chords"], await mark.ReadAsync(id));

        // Deleting a message takes its file along.
        var second = await chat.AddFileAsync(olivia.Id, id, new MemoryStream(cipher), Ct);
        var with = await olivia.SayAsync(id, string.Empty, new ChatAttachment(second.Id, "grace.txt", "text/plain", sheet.Length, key, iv));
        await chat.DeleteMessageAsync(olivia.Id, with.Id, Ct);
        Assert.Null(await chat.OpenFileAsync(mark.Id, second.Id, Ct));
        Assert.Empty(Directory.EnumerateFiles(files, "*.bin", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Members_set_their_name_and_photo()
    {
        var (portal, chat, olivia, mark, _) = await StartAsync();
        await using var __ = portal;

        Assert.Equal(0, (await chat.AccountAsync(olivia.Id, Ct)).PhotoVersion);
        Assert.Null(await chat.PhotoAsync(mark.Id, olivia.Id, Ct));
        Assert.Equal(1, (await chat.AccountWithPhotoAsync(olivia.Id, new MemoryStream(Png), Ct)).PhotoVersion);
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2];
        Assert.Equal(2, await chat.SetPhotoAsync(olivia.Id, new MemoryStream(jpeg), Ct));
        var seen = (await chat.PhotoAsync(mark.Id, olivia.Id, Ct))!;
        Assert.Equal("image/jpeg", seen.ContentType);
        Assert.Equal(jpeg, seen.Data);
        byte[] webp = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, 1];
        Assert.Equal(3, await chat.SetPhotoAsync(olivia.Id, new MemoryStream(webp), Ct));
        Assert.Equal("image/webp", (await chat.PhotoAsync(mark.Id, olivia.Id, Ct))!.ContentType);
        Assert.Equal(3, (await chat.ChoicesAsync(mark.Id, Ct)).People.Single(p => p.Id == olivia.Id).PhotoVersion);

        // No scripts or pages dressed up as pictures, and nothing large.
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.SetPhotoAsync(olivia.Id, new MemoryStream(Encoding.UTF8.GetBytes("<svg onload=alert(1)>")), Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.SetPhotoAsync(olivia.Id, new MemoryStream(), Ct)));
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.SetPhotoAsync(olivia.Id, new MemoryStream([.. Png, .. new byte[ProfilePhoto.MaxBytes]]), Ct)));

        await chat.RemovePhotoAsync(olivia.Id, Ct);
        Assert.Null(await chat.PhotoAsync(mark.Id, olivia.Id, Ct));

        await chat.SetNameAsync(olivia.Id, " Olivia O. ", Ct);
        Assert.Equal("Olivia O.", (await chat.AccountAsync(olivia.Id, Ct)).Name);
        Assert.Equal(PortalErrorKind.Invalid, await RefusedAsync(() => chat.SetNameAsync(olivia.Id, " ", Ct)));
        // The new name shows on earlier messages too.
        var id = (await olivia.GroupAsync("Names", [mark])).Summary.Id;
        await olivia.SayAsync(id, "Hi");
        await chat.SetNameAsync(olivia.Id, "Liv", Ct);
        Assert.Equal("Liv", (await chat.MessagesAsync(mark.Id, id, null, null, Ct)).Messages[^1].SenderName);
    }

    [Fact]
    public async Task A_group_for_a_service_disappears_with_its_schedule()
    {
        var (portal, chat, olivia, mark, nora) = await StartAsync();
        await using var _ = portal;
        var today = DateOnly.FromDateTime(portal.Clock.GetUtcNow().UtcDateTime);
        var sunday = await portal.Schedules.CreateAsync(olivia.Id, today.AddDays(7), "Sunday service", cancellationToken: Ct);
        await portal.Schedules.CreateAsync(olivia.Id, today.AddDays(-3), "Last week", cancellationToken: Ct);
        await portal.Roles.AddAsync(olivia.Id, sunday, "Piano", mark.Id, null, Ct);
        await portal.Roles.AddAsync(olivia.Id, sunday, "Piano again", mark.Id, null, Ct);
        await portal.Roles.AddAsync(olivia.Id, sunday, "Reader", null, "A guest", Ct);

        // The coming services, each with the members who have a task in it.
        var service = Assert.Single((await chat.ChoicesAsync(olivia.Id, Ct)).Services);
        Assert.Equal((sunday, "Sunday service"), (service.Id, service.Title));
        Assert.Equal([mark.Id], service.MemberIds);
        Assert.Null(service.ConversationId);

        var group = await olivia.GroupAsync("Sunday service", [mark], sunday);
        Assert.Equal(sunday, group.Summary.ScheduleId);
        Assert.Equal(today.AddDays(7 + Organisation.DefaultRetentionDays), group.Summary.ExpiresOn);
        Assert.Equal(group.Summary.Id, Assert.Single((await chat.ChoicesAsync(mark.Id, Ct)).Services).ConversationId);
        Assert.Null(Assert.Single((await chat.ChoicesAsync(nora.Id, Ct)).Services).ConversationId);
        var kept = await olivia.GroupAsync("Stays", [mark]);
        await olivia.SayAsync(group.Summary.Id, "See you Sunday");
        var (cipher, key, iv) = ChatCrypto.EncryptFile([1, 2, 3]);
        var file = await chat.AddFileAsync(olivia.Id, group.Summary.Id, new MemoryStream(cipher), Ct);
        await olivia.SayAsync(group.Summary.Id, "Setlist", new ChatAttachment(file.Id, "set.pdf", "application/pdf", 3, key, iv));

        // In the trash the schedule still holds its group; once it is really removed the group goes with it.
        await portal.Schedules.DeleteAsync(olivia.Id, sunday, Ct);
        Assert.Equal(2, (await chat.ListAsync(mark.Id, Ct)).Count);
        Assert.NotNull((await chat.GetAsync(mark.Id, group.Summary.Id, Ct)).Summary.ExpiresOn);
        portal.Clock.Advance(TimeSpan.FromDays(40));
        Assert.True(await portal.Schedules.PurgeExpiredAsync(Ct) >= 1);
        Assert.Equal(kept.Summary.Id, Assert.Single(await chat.ListAsync(mark.Id, Ct)).Id);
        Assert.Equal(PortalErrorKind.NotFound, await RefusedAsync(() => chat.GetAsync(olivia.Id, group.Summary.Id, Ct)));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(portal.DataDirectory, "organisations"), "*.bin", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_removed_member_and_a_removed_organisation_leave_no_chat_data()
    {
        var (portal, chat, olivia, mark, nora) = await StartAsync();
        await using var _ = portal;
        await nora.SetUpAsync();
        var group = (await olivia.GroupAsync("All", [mark, nora])).Summary.Id;
        var marks = (await mark.GroupAsync("Mark's own", [])).Summary.Id;
        await mark.DirectAsync(nora);
        await mark.SayAsync(group, "I was here");
        await chat.SetPhotoAsync(mark.Id, new MemoryStream(Png), Ct);

        await portal.Members.RemoveAsync(olivia.Id, mark.Id, Ct);

        var organisation = await portal.Portal.OrganisationOfAsync(olivia.Id, Ct);
        await using (var db = portal.Portal.For(organisation))
        {
            Assert.Equal(0, await db.ChatIdentities.CountAsync(i => i.UserId == mark.Id, Ct) + await db.ProfilePhotos.CountAsync(Ct)
                            + await db.ChatKeys.CountAsync(k => k.UserId == mark.Id, Ct) + await db.ChatMembers.CountAsync(m => m.UserId == mark.Id, Ct));
            Assert.False(await db.ChatConversations.AnyAsync(c => c.Id == marks, Ct));
        }

        // The group lives on without him, with his words under his name; the chat he had with Nora is gone.
        var left = Assert.Single(await chat.ListAsync(nora.Id, Ct));
        Assert.Equal(group, left.Id);
        var detail = await chat.GetAsync(nora.Id, group, Ct);
        Assert.Equal(2, detail.Members.Count);
        Assert.True(detail.NeedsRekey);
        var messages = (await chat.MessagesAsync(nora.Id, group, null, null, Ct)).Messages;
        Assert.Contains(messages, m => m.Kind == "text" && m.SenderName == "Mark Member");
        Assert.Contains(messages, m => m.Event == ChatApi.Events.Left && m.Subject == "Mark Member");

        await portal.Organisations.PurgeAsync(organisation, Ct);
        await using var all = portal.Portal.Unscoped();
        Assert.Equal(0, await all.ChatConversations.IgnoreQueryFilters().CountAsync(Ct) + await all.ChatMessages.IgnoreQueryFilters().CountAsync(Ct)
                        + await all.ChatIdentities.IgnoreQueryFilters().CountAsync(Ct) + await all.ChatMembers.IgnoreQueryFilters().CountAsync(Ct));
    }
}
