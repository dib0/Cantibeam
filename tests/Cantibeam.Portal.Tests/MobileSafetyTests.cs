using Bunit;
using Cantibeam.Mobile.Ui.Services;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>Blocking and reporting a member from the app's chat.</summary>
public sealed partial class MobileAppTests
{
    [Fact]
    public async Task A_member_is_reported_and_blocked_from_a_chat()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, _, chat, owner, mark, marks) = await ChatAppAsync(web);
        await using var _1 = app;
        using var _2 = marks;
        await marks.SetUpAsync();
        await chat.StartAsync(Ct);
        await chat.SetUpAsync(ChatPassword, false, Ct);
        var people = (await chat.ChoicesAsync(Ct)).People;
        var band = await chat.CreateAsync("group", "Band", [mark.Id], people, cancellationToken: Ct);
        await marks.SayAsync(band, "Rude words");

        // Reporting a message: the form says where the report goes, and the message's text goes along.
        var view = Open(app, band);
        Wait(view, "Rude words");
        Assert.Empty(view.FindAll("#report-reason"));
        Click(view, "Report");
        Wait(view, "Report Mark Member");
        Wait(view, "A report goes to the people who run this portal, with your name.");
        Click(view, "Cancel");
        view.WaitForAssertion(() => Assert.Empty(view.FindAll("#report-reason")));
        Click(view, "Report");
        Set(view, "#report-reason", "harassment");
        Set(view, "#report-details", "Please look at this");
        var mails = web.Mail.Sent.Count;
        await view.Find("form.card").SubmitAsync();
        Wait(view, "Your report was sent.");
        Assert.Empty(view.FindAll("#report-reason"));

        // This portal has no administrator: the owners get the report itself.
        var mail = Assert.Single(web.Mail.Sent.Skip(mails));
        Assert.Equal("olivia@example.org", mail.To);
        Assert.Null(mail.Link);
        foreach (var expected in new[]
                 {
                     "Olivia Owner reported Mark Member in the chat. Reason: Harassment or bullying.", "Group: Band", "Explanation: Please look at this",
                     "The reported message: Rude words", "As an owner you can remove a member under Organisation.",
                 })
        {
            Assert.Contains(expected, mail.Text, StringComparison.Ordinal);
        }

        // Without the text: the box is cleared.
        Click(view, "Report");
        view.WaitForAssertion(() => view.Find("#report-text").Change(false));
        mails = web.Mail.Sent.Count;
        await view.Find("form.card").SubmitAsync();
        view.WaitForAssertion(() => Assert.Equal(mails + 1, web.Mail.Sent.Count), TimeSpan.FromSeconds(20));
        Assert.DoesNotContain("Rude words", web.Mail.Sent[^1].Text, StringComparison.Ordinal);
        Assert.Contains("Reason: Spam.", web.Mail.Sent[^1].Text, StringComparison.Ordinal);

        // The member as such, from About; a report on an owner does not go to that owner.
        Click(view, "About");
        Wait(view, "Someone you block cannot write to you directly");
        Click(view, "Report");
        Wait(view, "Report Mark Member");
        Assert.Empty(view.FindAll("#report-text"));
        mails = web.Mail.Sent.Count;
        await view.Find("form.card").SubmitAsync();
        view.WaitForAssertion(() => Assert.Equal(mails + 1, web.Mail.Sent.Count), TimeSpan.FromSeconds(20));
        Assert.DoesNotContain("The reported message", web.Mail.Sent[^1].Text, StringComparison.Ordinal);
        mails = web.Mail.Sent.Count;
        await marks.Chat.ReportAsync(new ChatReportRequest(band, owner.Id, null, "other"), Ct);
        Assert.Equal(mails, web.Mail.Sent.Count);

        // Blocking: the member's messages in the group are left out on this phone.
        Click(view, "Block");
        Wait(view, "Unblock");
        Assert.True(chat.IsBlocked(mark.Id));
        Click(view, "About");
        Wait(view, "A message from someone you blocked.");
        Assert.DoesNotContain("Rude words", view.Markup, StringComparison.Ordinal);
        await marks.SayAsync(band, "More of the same");
        await UntilAsync(async () => (await chat.ListAsync(Ct)).Single(c => c.Id == band).LastSeq > 2);
        Assert.DoesNotContain("More of the same", view.Markup, StringComparison.Ordinal);

        // Neither can write to the other directly, in a new chat or an old one.
        var session = app.Services.GetRequiredService<MobileSession>();
        var refused = await Assert.ThrowsAsync<PortalClientException>(() => chat.CreateAsync("direct", null, [mark.Id], people, cancellationToken: Ct));
        Assert.Equal("You blocked this member. Unblock them to write to them.", refused.Message);
        await chat.SetBlockedAsync(mark.Id, false, Ct);
        var direct = await chat.CreateAsync("direct", null, [mark.Id], people, cancellationToken: Ct);
        await UntilAsync(async () => await marks.KeyAsync(direct) is not null);
        await marks.SayAsync(direct, "Hello");
        await session.Chat!.BlockAsync(mark.Id, Ct);
        await chat.SetBlockedAsync(mark.Id, true, Ct); // Twice changes nothing.
        refused = await Assert.ThrowsAsync<PortalClientException>(() => marks.SayAsync(direct, "Hello again"));
        Assert.Equal("You cannot write to this member.", refused.Message);
        var open = await chat.OpenAsync(direct, Ct);
        refused = await Assert.ThrowsAsync<PortalClientException>(() => chat.SendAsync(open, "Never mind", cancellationToken: Ct));
        Assert.Equal("You blocked this member. Unblock them to write to them.", refused.Message);

        // Not yourself, and not someone outside the organisation.
        await Assert.ThrowsAsync<PortalClientException>(() => chat.SetBlockedAsync(owner.Id, true, Ct));
        await Assert.ThrowsAsync<PortalClientException>(() => chat.SetBlockedAsync(Guid.NewGuid(), true, Ct));

        // Unblocked: everything is back.
        Click(view, "About");
        Click(view, "Unblock");
        Wait(view, "Block");
        Click(view, "About");
        Wait(view, "Rude words");
        Assert.False(chat.IsBlocked(mark.Id));
        await marks.SayAsync(direct, "Friends again");
    }
}
