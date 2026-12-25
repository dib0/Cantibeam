using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Cantibeam.Portal.Api;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.Services.Sync;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>The chat API over HTTP: for the chat page (the sign-in cookie) and for the mobile app (its token).</summary>
public sealed class ChatWebTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpResponseMessage> SendAsync(WebFixture web, HttpMethod method, string path, string? token, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(ChatEndpoints.WebPath + path, UriKind.Relative)) { Content = content };
        if (token is not null)
        {
            request.Headers.Add("RequestVerificationToken", token);
        }

        return await web.Client.SendAsync(request, Ct);
    }

    private static async Task<PortalUser> OwnerAsync(WebFixture web)
    {
        await using var scope = web.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>().FindByEmailAsync("olivia@example.org"))!;
    }

    private static async Task<PortalUser> AddMemberAsync(WebFixture web, PortalUser owner)
    {
        await using var scope = web.Services.CreateAsyncScope();
        var members = scope.ServiceProvider.GetRequiredService<MemberService>();
        await members.InviteAsync(owner.Id, "mark@example.org", token => new Uri("https://portal.test/invite/" + token), Ct);
        var (user, errors) = await members.AcceptInvitationAsync(web.Mail.LastToken(), "Mark Member", "another good password", Ct);
        Assert.Empty(errors);
        return user!;
    }

    [Fact]
    public async Task The_chat_page_talks_to_its_api_with_the_sign_in_and_an_antiforgery_token()
    {
        await using var web = await WebFixture.CreateAsync();

        // Not signed in: nothing of the chat.
        using (var anonymous = await SendAsync(web, HttpMethod.Get, "/me", null))
        {
            Assert.NotEqual(HttpStatusCode.OK, anonymous.StatusCode);
        }

        await web.RegisterAsync();
        var (status, html) = await web.GetAsync("/chat");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("id=\"chat-root\"", html, StringComparison.Ordinal);
        // The page's script and the picture previews it makes are allowed by the content security policy as it is.
        using (var script = await web.Client.GetAsync(new Uri("/js/chat/chat.js", UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        }

        using (var me = await SendAsync(web, HttpMethod.Get, "/me", null))
        {
            var account = (await me.Content.ReadFromJsonAsync(ChatJsonContext.Default.ChatAccountDto, Ct))!;
            Assert.Equal("Olivia Owner", account.Name);
            Assert.Null(account.Identity);
            Assert.Equal((25L * 1024 * 1024) + 64, account.MaxFileBytes); // 25 MB of file, and room for its encryption.
        }

        // Changing needs the antiforgery token.
        var made = ChatCrypto.CreateIdentity("our little secret", ChatApi.MinIterations);
        var identity = new SetIdentityRequest(made.Identity.PublicKey, made.Identity.WrappedPrivateKey, made.Identity.Salt, made.Identity.Iterations);
        using (var refused = await SendAsync(web, HttpMethod.Put, "/identity", null, JsonContent.Create(identity, ChatJsonContext.Default.SetIdentityRequest)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        var token = await web.TokenAsync("/chat");
        using (var set = await SendAsync(web, HttpMethod.Put, "/identity", token, JsonContent.Create(identity, ChatJsonContext.Default.SetIdentityRequest)))
        {
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
            Assert.Equal(1, (await set.Content.ReadFromJsonAsync(ChatJsonContext.Default.ChatAccountDto, Ct))!.Identity!.Version);
        }

        // What cannot be read as a request is refused; what the portal refuses comes back with its reason.
        using (var nonsense = await SendAsync(web, HttpMethod.Put, "/identity", token, new StringContent("{", System.Text.Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, nonsense.StatusCode);
        }

        using (var again = await SendAsync(web, HttpMethod.Put, "/identity", token, JsonContent.Create(identity with { PublicKey = "AAAA" }, ChatJsonContext.Default.SetIdentityRequest)))
        {
            Assert.False(again.IsSuccessStatusCode);
            Assert.False(string.IsNullOrWhiteSpace((await again.Content.ReadFromJsonAsync(ChatJsonContext.Default.MemberErrorDto, Ct))!.Message));
        }

        // The profile photo, as the profile page's script sends it.
        using var picture = new ByteArrayContent(Png);
        picture.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        using (var photo = await SendAsync(web, HttpMethod.Put, "/photo", token, picture))
        {
            Assert.Equal(1, (await photo.Content.ReadFromJsonAsync(ChatJsonContext.Default.ChatAccountDto, Ct))!.PhotoVersion);
        }

        var owner = await OwnerAsync(web);
        using (var shown = await SendAsync(web, HttpMethod.Get, $"/photo/{owner.Id}?v=1", null))
        {
            Assert.Equal("image/png", shown.Content.Headers.ContentType!.MediaType);
            Assert.Equal(Png, await shown.Content.ReadAsByteArrayAsync(Ct));
            Assert.Contains("nosniff", shown.Headers.GetValues("X-Content-Type-Options"));
        }

        using (var wrong = await SendAsync(web, HttpMethod.Put, "/photo", token, new ByteArrayContent([1, 2, 3])))
        {
            Assert.False(wrong.IsSuccessStatusCode);
        }

        using (var none = await SendAsync(web, HttpMethod.Get, $"/photo/{Guid.NewGuid()}", null))
        {
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        }

        // A chat that is not there, and the profile page showing the photo.
        using (var missing = await SendAsync(web, HttpMethod.Get, $"/conversations/{Guid.NewGuid()}", null))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        var (_, profile) = await web.GetAsync("/account/profile");
        Assert.Contains($"{ChatEndpoints.WebPath}/photo/{owner.Id}?v=1", profile, StringComparison.Ordinal);
        var (_, menu) = await web.GetAsync("/");
        Assert.Contains("href=\"/chat\"", menu, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_phones_chat_and_share_a_file_over_the_member_api()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var owner = await OwnerAsync(web);
        var mark = await AddMemberAsync(web, owner);
        using var olivias = await FakePhone.LinkedAsync(web, owner.Id);
        using var marks = await FakePhone.LinkedAsync(web, mark.Id, "Mark's phone");
        var olivia = new ChatClient(olivias.Portal);
        var other = new ChatClient(marks.Portal);

        var mine = ChatCrypto.CreateIdentity("our little secret", ChatApi.MinIterations);
        var theirs = ChatCrypto.CreateIdentity("marks chat password", ChatApi.MinIterations);
        var account = await olivia.SetIdentityAsync(new SetIdentityRequest(mine.Identity.PublicKey, mine.Identity.WrappedPrivateKey, mine.Identity.Salt, mine.Identity.Iterations), Ct);
        await other.SetIdentityAsync(new SetIdentityRequest(theirs.Identity.PublicKey, theirs.Identity.WrappedPrivateKey, theirs.Identity.Salt, theirs.Identity.Iterations), Ct);
        Assert.Equal(owner.Id, account.UserId);
        Assert.Equal(account.Identity, (await olivia.AccountAsync(Ct)).Identity);

        await olivia.SetNameAsync("Olivia O.", Ct);
        Assert.Equal(1, (await olivia.SetPhotoAsync(Png, Ct)).PhotoVersion);
        Assert.Equal(Png, (await other.PhotoAsync(owner.Id, 1, Ct))!.Value.Data);
        await olivia.RemovePhotoAsync(Ct);
        Assert.Null(await other.PhotoAsync(owner.Id, 1, Ct));

        var choices = await olivia.ChoicesAsync(Ct);
        Assert.Equal(theirs.Identity.PublicKey, choices.People.Single(p => p.Id == mark.Id).PublicKey);

        // A group, made by Olivia with a key for both.
        var id = Guid.NewGuid();
        var key = ChatCrypto.NewConversationKey();
        var detail = await olivia.CreateAsync(new NewConversationRequest(id, "group", "Band", [mark.Id], new Dictionary<Guid, string>
        {
            [owner.Id] = ChatCrypto.WrapKey(key, mine.Identity.PublicKey, id, 1), [mark.Id] = ChatCrypto.WrapKey(key, theirs.Identity.PublicKey, id, 1),
        }), Ct);
        Assert.True(detail.IsAdmin);
        Assert.Equal("Band", Assert.Single(await other.ListAsync(Ct)).Name);
        Assert.Equal("Worship band", (await olivia.RenameAsync(id, "Worship band", Ct)).Summary.Name);
        Assert.True((await olivia.SetAdminAsync(id, mark.Id, true, Ct)).Members.Single(m => m.UserId == mark.Id).IsAdmin);

        // A file: encrypted on Olivia's phone, read on Mark's.
        var (cipher, fileKey, iv) = ChatCrypto.EncryptFile("Amazing grace in G"u8.ToArray());
        var stored = await olivia.UploadFileAsync(id, cipher, Ct);
        var body = ChatCrypto.Encrypt(key, id, 1, owner.Id, new ChatContent("The chords", new ChatAttachment(stored.Id, "chords.txt", "text/plain", 18, fileKey, iv)));
        var sent = await olivia.SendAsync(id, new NewChatMessageRequest(Guid.NewGuid(), 1, body, stored.Id), Ct);

        var marksDetail = await other.GetAsync(id, Ct);
        var marksKey = ChatCrypto.UnwrapKey(Assert.Single(marksDetail.Keys).Envelope, theirs.PrivateKey, id, 1)!;
        var page = await other.MessagesAsync(id, cancellationToken: Ct);
        var read = ChatCrypto.Decrypt(marksKey, id, page.Messages.Single(m => m.Id == sent.Id))!;
        Assert.Equal("The chords", read.Text);
        Assert.Equal("Amazing grace in G"u8.ToArray(), ChatCrypto.DecryptFile((await other.DownloadFileAsync(read.File!.Id, Ct))!, read.File.Key, read.File.Iv));
        Assert.Null(await other.DownloadFileAsync(Guid.NewGuid(), Ct));
        await other.MarkReadAsync(id, page.LastSeq, Ct);
        Assert.Equal(0, Assert.Single(await other.ListAsync(Ct)).Unread);
        Assert.Empty((await other.MessagesAsync(id, after: page.LastSeq, cancellationToken: Ct)).Messages);
        Assert.NotEmpty((await other.MessagesAsync(id, before: page.LastSeq, cancellationToken: Ct)).Messages);

        // A message under a key version that is not the chat's is refused as changed; a wrong request with the portal's reason.
        var stale = await Assert.ThrowsAsync<PortalClientException>(() => olivia.SendAsync(id, new NewChatMessageRequest(Guid.NewGuid(), 2, body), Ct));
        Assert.Equal(PortalFailure.Changed, stale.Failure);
        await Assert.ThrowsAsync<PortalClientException>(() => olivia.RenameAsync(id, " ", Ct));

        await olivia.DeleteMessageAsync(sent.Id, Ct);
        Assert.True((await other.MessagesAsync(id, cancellationToken: Ct)).Messages.Single(m => m.Id == sent.Id).Deleted);

        // Mark is removed and added again; the chat then waits for a new key, which Olivia's phone makes.
        await olivia.RemoveMemberAsync(id, mark.Id, Ct);
        Assert.Empty(await other.ListAsync(Ct));
        var back = await olivia.AddMemberAsync(id, new AddChatMemberRequest(mark.Id), Ct);
        Assert.True(back.NeedsRekey);
        var next = ChatCrypto.NewConversationKey();
        var rekeyed = await olivia.PutKeysAsync(id, new ChatKeysRequest(2, back.Members.ToDictionary(m => m.UserId, m => ChatCrypto.WrapKey(next, m.PublicKey!, id, 2))), Ct);
        Assert.Equal(2, rekeyed.KeyVersion);
        Assert.False(rekeyed.NeedsRekey);

        await olivia.DeleteAsync(id, Ct);
        Assert.Empty(await olivia.ListAsync(Ct));

        // A desktop app's token is not one for the chat.
        await using var scope = web.Services.CreateAsyncScope();
        var links = scope.ServiceProvider.GetRequiredService<AppLinkService>();
        var verifier = new string('d', 50);
        var code = await links.CreateCodeAsync(owner.Id, "Church PC", "http://127.0.0.1:5000/callback", Secrets.PkceChallenge(verifier), Ct);
        var desktop = await links.ExchangeCodeAsync(code, verifier, "http://127.0.0.1:5000/callback", SyncApi.DesktopClientId, Ct);
        using var http = new HttpClient(((TestServer)web.Services.GetRequiredService<IServer>()).CreateHandler()) { BaseAddress = FakePhone.PortalAddress };
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/v1/member/chat/me", UriKind.Relative));
        request.Headers.Authorization = WebFixture.Bearer(desktop.AccessToken);
        using var answer = await http.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
    }

    [Fact]
    public async Task An_owner_sets_the_logo_of_the_organisation_and_every_member_sees_it()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var owner = await OwnerAsync(web);
        var mark = await AddMemberAsync(web, owner);
        var token = await web.TokenAsync("/organisation");

        // None yet: nothing in the menu bar, nothing to fetch.
        var (_, before) = await web.GetAsync("/organisation");
        Assert.DoesNotContain("class=\"org-logo", before, StringComparison.Ordinal);
        Assert.Contains("id=\"org-logo\"", before, StringComparison.Ordinal);
        using (var none = await SendAsync(web, HttpMethod.Get, "/logo", null))
        {
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        }

        // The owner's browser sends it, as the organisation page's script does; without the token it is refused.
        using (var refused = await SendAsync(web, HttpMethod.Put, "/logo", null, new ByteArrayContent(Png)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        using (var set = await SendAsync(web, HttpMethod.Put, "/logo", token, new ByteArrayContent(Png)))
        {
            Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        }

        using (var wrong = await SendAsync(web, HttpMethod.Put, "/logo", token, new ByteArrayContent("<svg/>"u8.ToArray())))
        {
            Assert.False(wrong.IsSuccessStatusCode);
        }

        using (var large = await SendAsync(web, HttpMethod.Put, "/logo", token, new ByteArrayContent([.. Png, .. new byte[301 * 1024]])))
        {
            Assert.False(large.IsSuccessStatusCode);
        }

        using (var shown = await SendAsync(web, HttpMethod.Get, "/logo?v=1", null))
        {
            Assert.Equal("image/png", shown.Content.Headers.ContentType!.MediaType);
            Assert.Equal(Png, await shown.Content.ReadAsByteArrayAsync(Ct));
        }

        // It shows in the menu bar and on the organisation's page.
        var (_, page) = await web.GetAsync("/organisation");
        Assert.Contains($"{ChatEndpoints.WebPath}/logo?v=1", page, StringComparison.Ordinal);
        Assert.Contains("org-logo-large", page, StringComparison.Ordinal);
        Assert.Contains("Remove logo", page, StringComparison.Ordinal);
        var (_, home) = await web.GetAsync("/");
        Assert.Contains("class=\"org-logo\"", home, StringComparison.Ordinal);

        // A member who is no owner sees it (also on a phone, with the profile saying which version) and cannot change it.
        using var marks = await FakePhone.LinkedAsync(web, mark.Id);
        var chat = new ChatClient(marks.Portal);
        Assert.Equal(1, (await marks.Client.OverviewAsync(Ct)).Profile.LogoVersion);
        Assert.Equal(Png, (await chat.LogoAsync(1, Ct))!.Value.Data);
        await using var scope = web.Services.CreateAsyncScope();
        var organisations = scope.ServiceProvider.GetRequiredService<OrganisationService>();
        using (var stream = new MemoryStream(Png))
        {
            await Assert.ThrowsAsync<Cantibeam.Portal.Services.PortalException>(() => organisations.SetLogoAsync(mark.Id, stream, Ct));
        }

        await Assert.ThrowsAsync<Cantibeam.Portal.Services.PortalException>(() => organisations.RemoveLogoAsync(mark.Id, Ct));

        // A second picture gets the next version; removing it takes it away everywhere.
        using (var stream = new MemoryStream(Png))
        {
            Assert.Equal(2, await organisations.SetLogoAsync(owner.Id, stream, Ct));
        }

        Assert.Equal(2, (await organisations.GetAsync(mark.Id, Ct)).LogoVersion);
        await organisations.RemoveLogoAsync(owner.Id, Ct);
        Assert.Equal(0, await organisations.LogoVersionAsync(mark.Id, Ct));
        Assert.Null(await chat.LogoAsync(2, Ct));
        Assert.Null(await organisations.LogoAsync(owner.Id, Ct));
    }
}
