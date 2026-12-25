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
        Wait(view, "A report goes to the owners of your organisation, with your name.");
        Click(view, "Cancel");
        view.WaitForAssertion(() => Assert.Empty(view.FindAll("#report-reason")));
        Click(view, "Report");
        Set(view, "#report-reason", "harassment");
        Set(view, "#report-details", "Please look at this");
        view.WaitForAssertion(() => view.Find("form.card").Submit());
        Wait(view, "Your report was sent.");
        Assert.Empty(view.FindAll("#report-reason"));
        var safety = web.Services.GetRequiredService<Cantibeam.Portal.Services.Chat.ChatSafety>();
        var report = Assert.Single(await safety.ListReportsAsync(owner.Id, Ct));
        Assert.Equal(("Olivia Owner", "Mark Member", "Band", "harassment", "Please look at this", "Rude words"),
            (report.ReporterName, report.ReportedName, report.ConversationName, report.Reason, report.Details, report.Quote));

        // Without the text: the box is cleared.
        Click(view, "Report");
        view.WaitForAssertion(() => view.Find("#report-text").Change(false));
        view.WaitForAssertion(() => view.Find("form.card").Submit());
        await UntilAsync(async () => (await safety.ListReportsAsync(owner.Id, Ct)).Count == 2);
        report = (await safety.ListReportsAsync(owner.Id, Ct))[0];
        Assert.True(report.AboutMessage);
        Assert.Equal(("spam", string.Empty), (report.Reason, report.Quote));

        // The member as such, from About.
        Click(view, "About");
        Wait(view, "Someone you block cannot write to you directly");
        Click(view, "Report");
        Wait(view, "Report Mark Member");
        Assert.Empty(view.FindAll("#report-text"));
        view.WaitForAssertion(() => view.Find("form.card").Submit());
        await UntilAsync(async () => (await safety.ListReportsAsync(owner.Id, Ct)).Count == 3);
        Assert.False((await safety.ListReportsAsync(owner.Id, Ct))[0].AboutMessage);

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
