using System.Security.Cryptography;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Administration;
using Cantibeam.Portal.Services.Chat;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>Reports members make in the chat, as the administrator gets and handles them.</summary>
public sealed partial class WebAdminTests
{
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

    [Fact]
    public async Task A_report_from_the_chat_is_mailed_to_the_administrator_and_handled_on_the_reports_page()
    {
        await using var started = await StartAsync();
        var web = started.Web;
        using var member = web.NewBrowser();
        await web.RegisterAsync(client: member);
        var owner = await UserAsync(web, "olivia@example.org");
        var mark = await JoinAsync(web, owner, "mark@example.org", "Mark Member");
        var tom = await JoinAsync(web, owner, "tom@example.org", "Tom Third");
        using var olivia = await ChatterAsync(web, owner);
        using var marks = await ChatterAsync(web, mark);
        using var toms = await ChatterAsync(web, tom);
        var band = await olivia.StartAsync("group", "Band", marks);
        var direct = await olivia.StartAsync("direct", null, marks);
        var rude = await marks.SayAsync(band);
        var mine = await olivia.SayAsync(band);
        var note = await marks.SayAsync(direct);

        Assert.Contains("No reports.", (await web.GetAsync("/admin/reports")).Html, StringComparison.Ordinal);
        Assert.DoesNotContain("open reports", (await web.GetAsync("/admin")).Html, StringComparison.Ordinal);

        // What cannot be reported: without a reason, with a book of an explanation, yourself, from a chat you are not
        // in, a message of someone else than the one named, or someone who is not in the chat.
        await RefusedAsync(() => olivia.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, rude, "because"), Ct), "Choose what is wrong.");
        await RefusedAsync(() => olivia.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, rude, "spam", new string('x', 1001)), Ct), "Keep your explanation under 1000 characters.");
        const string Gone = "This item no longer exists.";
        await RefusedAsync(() => olivia.Chat.ReportAsync(new ChatReportRequest(band, owner.Id, mine, "spam"), Ct), Gone);
        await RefusedAsync(() => toms.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, rude, "spam"), Ct), Gone);
        await RefusedAsync(() => olivia.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, mine, "spam"), Ct), Gone);
        await RefusedAsync(() => olivia.Chat.ReportAsync(new ChatReportRequest(band, tom.Id, null, "spam"), Ct), Gone);
        await RefusedAsync(() => olivia.Chat.ReportAsync(new ChatReportRequest(band, Guid.NewGuid(), null, "spam"), Ct), Gone);
        Assert.Empty(await ReportsAsync(web));

        // A message, with what it says and a word about it.
        var mails = web.Mail.Sent.Count;
        await olivia.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, rude, "harassment", " Not kind at all ", "You fool"), Ct);
        var mail = Assert.Single(web.Mail.Sent.Skip(mails));
        Assert.Equal(Admin, mail.To);
        Assert.Equal("A member reported something in the chat", mail.Subject);
        Assert.Equal("Olivia Owner of St. Example reported Mark Member in the chat. Reason: Harassment or bullying. The report is on the administration pages.", mail.Text);
        Assert.Equal("http://localhost/admin/reports", mail.Link!.AbsoluteUri);
        Assert.Contains("1 open reports from the chat", (await web.GetAsync("/admin")).Html, StringComparison.Ordinal);
        var page = (await web.GetAsync("/admin/reports")).Html;
        foreach (var expected in new[] { "Olivia Owner reported Mark Member", "St. Example", "In the group Band", "Harassment or bullying", "Not kind at all", "You fool", "Mark as handled", $"/admin/accounts/{mark.Id}" })
        {
            Assert.Contains(expected, page, StringComparison.Ordinal);
        }

        // The member as such, in a chat between two: what a device sends as the message's text is not kept then.
        await marks.Chat.ReportAsync(new ChatReportRequest(direct, owner.Id, null, "other", null, "Words nobody reported"), Ct);
        // A message without its text.
        await olivia.Chat.ReportAsync(new ChatReportRequest(direct, mark.Id, note, "spam"), Ct);
        page = (await web.GetAsync("/admin/reports")).Html;
        Assert.Contains("In a chat between the two of them", page, StringComparison.Ordinal);
        Assert.Contains("Sent without its text.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Words nobody reported", page, StringComparison.Ordinal);
        Assert.Contains("Something else", page, StringComparison.Ordinal);

        // Handled, and opened again.
        var first = (await ReportsAsync(web)).Single(r => r.MessageId == rude);
        page = await PostAsync(web, "/admin/reports", "report-" + first.Id);
        Assert.Contains("The report is marked as handled.", page, StringComparison.Ordinal);
        Assert.Contains("Open again", page, StringComparison.Ordinal);
        Assert.Contains("2 open reports from the chat", (await web.GetAsync("/admin")).Html, StringComparison.Ordinal);
        // The open ones come first.
        Assert.True(page.IndexOf("Sent without its text.", StringComparison.Ordinal) < page.IndexOf("You fool", StringComparison.Ordinal));
        Assert.Contains("The report is open again.", await PostAsync(web, "/admin/reports", "report-" + first.Id), StringComparison.Ordinal);
        Assert.Null((await ReportsAsync(web)).Single(r => r.Id == first.Id).HandledAt);

        // Only the administrator, and only a report that exists.
        Guid admin;
        await using (var db = web.Services.GetRequiredService<PortalDb>().Unscoped())
        {
            admin = (await db.Administrators.AsNoTracking().SingleAsync(Ct)).Id;
        }

        await using (var scope = web.Services.CreateAsyncScope())
        {
            var administration = scope.ServiceProvider.GetRequiredService<PortalAdministration>();
            await Assert.ThrowsAsync<PortalException>(() => administration.SetReportHandledAsync(admin, Guid.NewGuid(), true, Ct));
            await Assert.ThrowsAsync<PortalException>(() => administration.ListReportsAsync(owner.Id, Ct));
            await Assert.ThrowsAsync<PortalException>(() => administration.SetReportHandledAsync(owner.Id, first.Id, true, Ct));
            await administration.SetReportHandledAsync(admin, first.Id, true, Ct);
        }

        // A mail that cannot be sent does not lose the report.
        web.Mail.Failure = new InvalidOperationException("No mail server.");
        await olivia.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, null, "inappropriate"), Ct);
        web.Mail.Failure = null;
        Assert.Equal(4, (await ReportsAsync(web)).Count);
        Assert.Contains("Inappropriate content", (await web.GetAsync("/admin/reports")).Html, StringComparison.Ordinal);

        // Not without end: ten a day for one member.
        for (var i = 3; i < ChatApi.ReportsPerDay; i++)
        {
            await olivia.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, null, "spam"), Ct);
        }

        await RefusedAsync(() => olivia.Chat.ReportAsync(new ChatReportRequest(band, mark.Id, null, "spam"), Ct), "You sent many reports today. Try again tomorrow.");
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
        started.Clock.Advance(ChatSafety.HandledLifetime + TimeSpan.FromDays(1));
        Assert.Equal(1, await PurgeAsync());
        Assert.DoesNotContain(await ReportsAsync(web), r => r.Id == first.Id);
        started.Clock.Advance(ChatSafety.ReportLifetime);
        Assert.Equal(all - 1, await PurgeAsync());
    }
}
