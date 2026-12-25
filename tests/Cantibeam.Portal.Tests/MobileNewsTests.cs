using Bunit;
using Cantibeam.Mobile.Ui.Layout;
using Cantibeam.Mobile.Ui.Pages;
using Cantibeam.Mobile.Ui.Services;
using Cantibeam.Sync.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>The app's notifications for new chat messages and notes.</summary>
public sealed partial class MobileAppTests
{
    [Fact]
    public async Task Notifications_tell_once_about_new_messages_and_notes()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, chat, owner, mark, marks) = await ChatAppAsync(web);
        await using var _1 = app;
        using var _2 = marks;
        await marks.SetUpAsync();
        await chat.StartAsync(Ct);
        await chat.SetUpAsync(ChatPassword, false, Ct);
        var id = await chat.CreateAsync("direct", null, [mark.Id], (await chat.ChoicesAsync(Ct)).People, cancellationToken: Ct);
        await marks.SayAsync(id, "Old news");
        var news = app.Services.GetRequiredService<MobileNews>();

        // Off until the person turns them on.
        Assert.Empty(await news.CheckAsync(Ct));
        Assert.False(phone.Watching);

        // The phone refuses: the page says so and nothing is turned on.
        var more = app.Render<More>();
        phone.Allow = false;
        Click(more, "Turn on notifications");
        Wait(more, "Notifications for Cantibeam are turned off in the phone's settings.");
        Assert.False(news.IsOn);

        // Allowed: the phone keeps checking, and what was already unread is not announced.
        phone.Allow = true;
        Click(more, "Turn on notifications");
        Wait(more, "Turn off notifications");
        Assert.True(news.IsOn);
        Assert.True(phone.Watching);
        Assert.Empty(await news.CheckAsync(Ct));
        Assert.Empty(phone.Notices);

        // A new message: one notification for the chat, without what the message says, and only once.
        await marks.SayAsync(id, "The secret plan");
        var message = Assert.Single(await news.CheckAsync(Ct));
        Assert.Equal("Mark Member", message.Title);
        Assert.Equal("2 new messages", message.Text);
        Assert.Equal("chat/" + id.ToString("D"), message.Route);
        Assert.Equal(message, Assert.Single(phone.Notices));
        Assert.Empty(await news.CheckAsync(Ct));

        // The chat that is open on screen gets none, also not later for the same message.
        news.Viewing = message.Route;
        await marks.SayAsync(id, "While you look");
        Assert.Empty(await news.CheckAsync(Ct));
        news.Viewing = "songs";
        Assert.Empty(await news.CheckAsync(Ct));

        // A note: who wrote it and what it says, on one line; a long one is cut short.
        await marks.Member.SendNoteAsync(new NewNoteRequest(owner.Id, "Bring\nthe cables"), Ct);
        var note = Assert.Single(await news.CheckAsync(Ct));
        Assert.Equal("Note from Mark Member", note.Title);
        Assert.Equal("Bring the cables", note.Text);
        Assert.Equal("notes", note.Route);
        Assert.NotEqual(message.Id, note.Id);
        await marks.Member.SendNoteAsync(new NewNoteRequest(owner.Id, new string('a', 200)), Ct);
        Assert.Equal(new string('a', 140) + "…", Assert.Single(await news.CheckAsync(Ct)).Text);
        Assert.Empty(await news.CheckAsync(Ct));
        Assert.Equal(3, phone.Notices.Count);

        // A chat that started after notifications were turned on is announced too.
        var band = await chat.CreateAsync("group", "Band", [mark.Id], (await chat.ChoicesAsync(Ct)).People, cancellationToken: Ct);
        await marks.SayAsync(band, "Hello band");
        var first = Assert.Single(await news.CheckAsync(Ct));
        Assert.Equal("Band", first.Title);
        Assert.Equal("chat/" + band.ToString("D"), first.Route);

        // Turned off: nothing is shown and the phone stops checking.
        Click(more, "Turn off notifications");
        Wait(more, "Turn on notifications");
        Assert.False(phone.Watching);
        await marks.SayAsync(id, "Nobody hears this");
        Assert.Empty(await news.CheckAsync(Ct));
        Assert.Equal(4, phone.Notices.Count);
    }

    [Fact]
    public async Task The_open_app_looks_for_news_itself_and_a_tapped_notification_opens_its_page()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, chat, _, mark, marks) = await ChatAppAsync(web);
        await using var _1 = app;
        using var _2 = marks;
        await marks.SetUpAsync();
        await chat.StartAsync(Ct);
        await chat.SetUpAsync(ChatPassword, false, Ct);
        var id = await chat.CreateAsync("direct", null, [mark.Id], (await chat.ChoicesAsync(Ct)).People, cancellationToken: Ct);
        var news = app.Services.GetRequiredService<MobileNews>();
        news.Interval = TimeSpan.FromMilliseconds(150);
        Assert.True(await news.TurnOnAsync(Ct));

        // The app was opened by tapping a notification: it goes to that page once it has started.
        phone.Tap("notes");
        var layout = app.Render<MainLayout>();
        WaitAt(app, layout, "/notes");
        Assert.Equal("notes", news.Viewing);
        Assert.True(phone.Watching);

        // While it is open, it finds a new message by itself and counts it on the Chat tab.
        await marks.SayAsync(id, "Are you there?");
        await UntilAsync(() => Task.FromResult(phone.Notices.Count == 1));
        layout.WaitForAssertion(() => Assert.StartsWith("1", layout.Find(".tab-count").TextContent, StringComparison.Ordinal), TimeSpan.FromSeconds(20));

        // Tapping it opens the chat.
        phone.Tap(phone.Notices[0].Route);
        WaitAt(app, layout, "/chat/" + id.ToString("D"));
        Assert.Equal("chat/" + id.ToString("D"), news.Viewing);

        // Signing out turns notifications off: the next member of this phone starts clean.
        var more = app.Render<More>();
        Click(more, "Sign out");
        Click(more, "Yes, sign out");
        await UntilAsync(() => Task.FromResult(!phone.Stored.ContainsKey("cantibeam.notify") && !phone.Watching));
        Assert.Empty(await news.CheckAsync(Ct));
        Assert.False(news.IsOn);
    }
}
