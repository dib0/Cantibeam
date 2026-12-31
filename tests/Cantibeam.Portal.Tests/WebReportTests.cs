using System.Security.Cryptography;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Chat;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.Services.Sync;
using Cantibeam.Portal.ViewModels;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>Reports members make in the chat, as the organisation's owners get and handle them.</summary>
public sealed class WebReportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A phone with chat keys, as the app has after the chat password was set.
    private sealed class Chatter(FakePhone phone, Guid userId) : IDisposable
    {
        private readonly NewChatIdentity _keys = ChatCrypto.CreateIdentity("a chat password", ChatApi.MinIterations);

        public Guid UserId { get; } = userId;

        public ChatClient Chat { get; } = new(phone.Portal);

        public string PublicKey => _keys.Identity.PublicKey;

        public async Task<Chatter> ReadyAsync()
        {
            var i = _keys.Identity;
            await Chat.SetIdentityAsync(new SetIdentityRequest(i.PublicKey, i.WrappedPrivateKey, i.Salt, i.Iterations), Ct);
            return this;
        }

        public async Task<Guid> StartAsync(string kind, string? name, params Chatter[] others)
        {
            var id = Guid.NewGuid();
            var key = RandomNumberGenerator.GetBytes(32);
            var keys = others.Append(this).ToDictionary(c => c.UserId, c => ChatCrypto.WrapKey(key, c.PublicKey, id, 1));
            await Chat.CreateAsync(new NewConversationRequest(id, kind, name, [.. others.Select(o => o.UserId)], keys), Ct);
            return id;
        }

        // The portal cannot read a message, so any bytes of the right shape will do here.
        public async Task<Guid> SayAsync(Guid chat) =>
            (await Chat.SendAsync(chat, new NewChatMessageRequest(Guid.NewGuid(), 1, Convert.ToBase64String(RandomNumberGenerator.GetBytes(48))), Ct)).Id;

        public void Dispose() => phone.Dispose();
    }

    private static async Task<PortalUser> JoinAsync(WebFixture web, PortalUser owner, string email, string name)
    {
        await using var scope = web.Services.CreateAsyncScope();
        var members = scope.ServiceProvider.GetRequiredService<MemberService>();
        await members.InviteAsync(owner.Id, email, token => new Uri("https://portal.test/invite/" + token), Ct);
        var (user, errors) = await members.AcceptInvitationAsync(web.Mail.LastToken(), name, "another good password", Ct);
        Assert.Empty(errors);
        return user!;
    }

    private static async Task<Chatter> ChatterAsync(WebFixture web, PortalUser user) =>
        await new Chatter(await FakePhone.LinkedAsync(web, user.Id), user.Id).ReadyAsync();

    private static async Task<List<ChatReport>> ReportsAsync(WebFixture web)
    {
        await using var db = web.Services.GetRequiredService<PortalDb>().Unscoped();
        return await db.ChatReports.IgnoreQueryFilters().AsNoTracking().ToListAsync(Ct);
    }

    private static async Task RefusedAsync(Func<Task> work, string reason)
    {
        var refused = await Assert.ThrowsAsync<PortalClientException>(work);
        Assert.Equal(reason, refused.Message);
    }

    private static async Task<PortalUser> UserAsync(WebFixture web, string email)
    {
        await using var db = web.Services.GetRequiredService<PortalDb>().Unscoped();
        return await db.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct);
    }

    private static async Task<string> PageAsync(WebFixture web, HttpClient? client = null) => (await web.GetAsync("/organisation", client)).Html;

    [Fact]
    public async Task A_report_from_the_chat_is_mailed_to_the_owners_and_handled_on_the_organisation_page()
    {
        var clock = new ShiftedClock();
        await using var web = await WebFixture.CreateAsync(settings: new Dictionary<string, string?> { ["Portal:PublicUrl"] = "http://localhost" }, clock: clock);
        await web.RegisterAsync();
        var owner = await UserAsync(web, "olivia@example.org");
        var mark = await JoinAsync(web, owner, "mark@example.org", "Mark Member");
        var tom = await JoinAsync(web, owner, "tom@example.org", "Tom Third");
        using var olivia = await ChatterAsync(web, owner);
        using var marks = await ChatterAsync(web, mark);
        using var toms = await ChatterAsync(web, tom);
        var band = await olivia.StartAsync("group", "Band", marks, toms);
        var direct = await olivia.StartAsync("direct", null, marks);
        var pair = await marks.StartAsync("direct", null, toms);
        var rude = await marks.SayAsync(band);
        var mine = await olivia.SayAsync(band);
        var note = await marks.SayAsync(direct);

        var page = await PageAsync(web);
        Assert.Contains("Reports from the chat", page, StringComparison.Ordinal);
        Assert.Contains("No reports.", page, StringComparison.Ordinal);

        // What cannot be reported: without a reason, with a book of an explanation, yourself, from a chat you are not
        // in, a message of someone else than the one named, or someone who is not in the chat.
        await RefusedAsync(() => toms.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, rude, "because"), Ct), "Choose what is wrong.");
        await RefusedAsync(() => toms.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, rude, "spam", new string('x', 1001)), Ct), "Keep your explanation under 1000 characters.");
        const string Gone = "This item no longer exists.";
        await RefusedAsync(() => olivia.Chat.ReportAsync(new ChatReportRequest(band, owner.Id, mine, "spam"), Ct), Gone);
        await RefusedAsync(() => toms.Chat.ReportAsync(new ChatReportRequest(direct, mark.Id, note, "spam"), Ct), Gone);
        await RefusedAsync(() => toms.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, mine, "spam"), Ct), Gone);
        await RefusedAsync(() => toms.Chat.ReportAsync(new ChatReportRequest(pair, owner.Id, null, "spam"), Ct), Gone);
        await RefusedAsync(() => toms.Chat.ReportAsync(new ChatReportRequest(band, Guid.NewGuid(), null, "spam"), Ct), Gone);
        Assert.Empty(await ReportsAsync(web));

        // A message, with what it says and a word about it: the owner gets a mail that says no more than that.
        var mails = web.Mail.Sent.Count;
        await toms.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, rude, "harassment", " Not kind at all ", "You fool"), Ct);
        var mail = Assert.Single(web.Mail.Sent.Skip(mails));
        Assert.Equal("olivia@example.org", mail.To);
        Assert.Equal("A member reported something in the chat", mail.Subject);
        Assert.Equal("Tom Third reported Mark Member in the chat. Reason: Harassment or bullying. The report is on the Organisation page.", mail.Text);
        Assert.Equal("http://localhost/organisation#reports", mail.Link!.AbsoluteUri);
        // Until it is handled, every page tells an owner at its top.
        const string OneWaits = "A report from the chat waits for an owner to look at it.";
        Assert.DoesNotContain(OneWaits, page, StringComparison.Ordinal);
        Assert.Contains(OneWaits, (await web.GetAsync("/")).Html, StringComparison.Ordinal);
        page = await PageAsync(web);
        Assert.Contains(OneWaits, page, StringComparison.Ordinal);
        foreach (var expected in new[] { "Tom Third reported Mark Member", "In the group Band", "Harassment or bullying", "Not kind at all", "You fool", "Mark as handled" })
        {
            Assert.Contains(expected, page, StringComparison.Ordinal);
        }

        // The member as such, in a chat between two: what a device sends as the message's text is not kept then.
        await toms.Chat.ReportAsync(new ChatReportRequest(pair, mark.Id, null, "other", null, "Words nobody reported"), Ct);
        // A message without its text; an owner who reports gets no mail about it.
        mails = web.Mail.Sent.Count;
        await olivia.Chat.ReportAsync(new ChatReportRequest(direct, mark.Id, note, "spam"), Ct);
        Assert.Equal(mails, web.Mail.Sent.Count);
        page = await PageAsync(web);
        Assert.Contains("In a chat between the two of them", page, StringComparison.Ordinal);
        Assert.Contains("Sent without its text.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Words nobody reported", page, StringComparison.Ordinal);
        Assert.Contains("Something else", page, StringComparison.Ordinal);

        // A member sees none of it, and cannot handle a report.
        using var member = web.NewBrowser();
        using (await web.SignInAsync("mark@example.org", "another good password", member))
        {
        }

        var forMember = await PageAsync(web, member);
        Assert.Contains("Only owners can change these settings.", forMember, StringComparison.Ordinal);
        Assert.DoesNotContain("Reports from the chat", forMember, StringComparison.Ordinal);
        Assert.DoesNotContain("reports from the chat wait", (await web.GetAsync("/", member)).Html, StringComparison.Ordinal);
        Assert.Contains("3 reports from the chat wait for an owner to look at them.", (await web.GetAsync("/schedules")).Html, StringComparison.Ordinal);
        var first = (await ReportsAsync(web)).Single(r => r.MessageId == rude);
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var safety = scope.ServiceProvider.GetRequiredService<ChatSafety>();
            await Assert.ThrowsAsync<PortalException>(() => safety.ListReportsAsync(mark.Id, Ct));
            await Assert.ThrowsAsync<PortalException>(() => safety.SetReportHandledAsync(mark.Id, first.Id, true, Ct));
            await Assert.ThrowsAsync<PortalException>(() => safety.SetReportHandledAsync(owner.Id, Guid.NewGuid(), true, Ct));
        }

        // Handled, and opened again, as the page does it.
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var s = scope.ServiceProvider;
            var vm = new OrganisationViewModel(FixedAuthentication.For(owner), s.GetRequiredService<OrganisationService>(), s.GetRequiredService<MemberService>(),
                s.GetRequiredService<AppLinkService>(), s.GetRequiredService<AuditLog>(), s.GetRequiredService<SharingService>(), s.GetRequiredService<ChatSafety>());
            await vm.LoadAsync();
            Assert.Equal(3, vm.Reports.Count);
            await vm.SetReportHandledAsync(first.Id, true);
            Assert.Equal("The report is marked as handled.", vm.Status);
            // The open ones come first.
            Assert.Equal(first.Id, vm.Reports[^1].Id);
            Assert.NotNull(vm.Reports[^1].HandledAt);
            Assert.Contains("Open again", await PageAsync(web), StringComparison.Ordinal);
            await vm.SetReportHandledAsync(first.Id, false);
            Assert.Equal("The report is open again.", vm.Status);
            Assert.All(vm.Reports, r => Assert.Null(r.HandledAt));
            await vm.SetReportHandledAsync(first.Id, true);
            Assert.Contains("2 reports from the chat wait", (await web.GetAsync("/")).Html, StringComparison.Ordinal);
            var others = vm.Reports.Where(r => r.HandledAt is null).Select(r => r.Id).ToList();
            foreach (var open in others)
            {
                await vm.SetReportHandledAsync(open, true);
            }

            // All handled: the notice is gone. Opened again, it is back.
            Assert.DoesNotContain("from the chat wait", (await web.GetAsync("/")).Html, StringComparison.Ordinal);
            foreach (var open in others)
            {
                await vm.SetReportHandledAsync(open, false);
            }

            Assert.Contains("2 reports from the chat wait", (await web.GetAsync("/")).Html, StringComparison.Ordinal);
        }

        // An owner who is reported does not get the mail, does not see the report and cannot handle it; another owner does.
        mails = web.Mail.Sent.Count;
        await marks.Chat.ReportAsync(new ChatReportRequest(direct, owner.Id, null, "inappropriate"), Ct);
        Assert.Equal(mails, web.Mail.Sent.Count);
        var about = (await ReportsAsync(web)).Single(r => r.ReportedUserId == owner.Id);
        Assert.DoesNotContain("Inappropriate content", await PageAsync(web), StringComparison.Ordinal);
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var safety = scope.ServiceProvider.GetRequiredService<ChatSafety>();
            await Assert.ThrowsAsync<PortalException>(() => safety.SetReportHandledAsync(owner.Id, about.Id, true, Ct));
            await scope.ServiceProvider.GetRequiredService<MemberService>().SetOwnerAsync(owner.Id, tom.Id, true, Ct);
            Assert.Contains(await safety.ListReportsAsync(tom.Id, Ct), r => r.Id == about.Id);
            await safety.SetReportHandledAsync(tom.Id, about.Id, true, Ct);
        }

        // A mail that cannot be sent does not lose the report.
        web.Mail.Failure = new InvalidOperationException("No mail server.");
        await marks.Chat.ReportAsync(new ChatReportRequest(pair, tom.Id, null, "spam"), Ct);
        web.Mail.Failure = null;
        Assert.Equal(5, (await ReportsAsync(web)).Count);

        // Not without end: ten a day for one member.
        for (var i = 2; i < ChatApi.ReportsPerDay; i++)
        {
            await toms.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, null, "spam"), Ct);
        }

        await RefusedAsync(() => toms.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, null, "spam"), Ct), "You sent many reports today. Try again tomorrow.");
        var all = (await ReportsAsync(web)).Count;

        // Blocks are the member's own, and nobody else's business.
        await olivia.Chat.BlockAsync(mark.Id, Ct);
        Assert.Equal([mark.Id], (await olivia.Chat.AccountAsync(Ct)).Blocked!);
        await using (var scope = web.Services.CreateAsyncScope())
        {
            Assert.Equal([mark.Id], await scope.ServiceProvider.GetRequiredService<ChatSafety>().BlockedAsync(owner.Id, Ct));
        }

        // Handled reports go after 90 days, every report after a year.
        async Task<int> PurgeAsync()
        {
            await using var scope = web.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ChatSafety>().PurgeReportsAsync(Ct);
        }

        Assert.Equal(0, await PurgeAsync());
        clock.Advance(ChatSafety.HandledLifetime + TimeSpan.FromDays(1));
        Assert.Equal(2, await PurgeAsync());
        Assert.DoesNotContain(await ReportsAsync(web), r => r.Id == first.Id);
        clock.Advance(ChatSafety.ReportLifetime);
        Assert.Equal(all - 2, await PurgeAsync());
    }
}
