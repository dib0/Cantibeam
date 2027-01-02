using Bunit;
using Cantibeam.Mobile.Ui.Layout;
using Cantibeam.Mobile.Ui.Pages;
using Cantibeam.Mobile.Ui.Services;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>Sharing a file with Cantibeam from another app on the phone: the app asks which schedule or chat it goes to.</summary>
public sealed partial class MobileAppTests
{
    [Fact]
    public async Task A_shared_file_opens_the_page_that_asks_where_it_goes()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, _) = await LinkedAsync(web);
        await using var _1 = app;
        var layout = app.Render<MainLayout>();
        Wait(layout, "Overview");

        phone.ShareWithCantibeam(new PickedFile("stage.png", "image/png", SmallPng));
        WaitAt(app, layout, "/share?n=1");
        // The file waits for the page, and is handed out once.
        Assert.Equal("stage.png", Assert.Single(phone.TakeSharedFiles()).Name);
        Assert.Empty(phone.TakeSharedFiles());
    }

    [Fact]
    public async Task A_shared_file_is_added_to_the_schedule_the_person_chooses()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, session) = await LinkedAsync(web);
        await using var _1 = app;
        var today = DateOnly.FromDateTime(DateTime.Today);
        await session.Client!.CreateScheduleAsync(new NewScheduleRequest(today.AddDays(-7), "Last week"), Ct);
        var id = (await session.Client.CreateScheduleAsync(new NewScheduleRequest(today.AddDays(3), "Morning service"), Ct)).Id;
        var ready = (await session.Client.CreateScheduleAsync(new NewScheduleRequest(today.AddDays(4), "Evening service"), Ct)).Id;
        await session.Client.ChangeScheduleAsync(ready, new ScheduleChangeRequest(Status: ScheduleStatus.Final), Ct);

        // Opened without a file (the page was called up again, say): there is nothing to choose.
        var empty = app.Render<Share>();
        Wait(empty, "There is no file to share.");

        // Several files at once; the notes are no file a schedule can show, and the film could not be read.
        phone.ShareWithCantibeam(
            new PickedFile("stage.png", "image/png", SmallPng),
            new PickedFile("notes.txt", "text/plain", [1, 2, 3]),
            new PickedFile("order.pdf", "application/pdf", "%PDF-1.4"u8.ToArray()),
            new PickedFile("film.mp4", "video/mp4", []));
        var page = app.Render<Share>();
        Wait(page, "stage.png");
        Wait(page, "1 kB");
        Wait(page, "order.pdf");
        Wait(page, "Could not be read, or too large to share");
        Wait(page, "Only the pictures, videos, music, PDF and PowerPoint files are added to a schedule.");
        // Only the coming schedules are offered; the chats ask for the chat password first.
        Wait(page, "Morning service");
        Assert.DoesNotContain("Last week", page.Markup, StringComparison.Ordinal);
        Wait(page, "Set a chat password");
        // A ready schedule is listed, but takes no files until it is a draft again.
        Wait(page, "A ready schedule takes no files. Put it back to draft first.");
        Assert.True(page.FindAll("button.row").First(b => b.TextContent.Contains("Evening service", StringComparison.Ordinal)).HasAttribute("disabled"));

        page.WaitForAssertion(() => page.FindAll("button.row").First(b => b.TextContent.Contains("Morning service", StringComparison.Ordinal)).Click());
        WaitAt(app, page, $"/schedules/{id}");
        Assert.Equal([("image", "stage.png"), ("presentation", "order.pdf")], (await session.Client.ScheduleAsync(id, Ct)).Items.Select(i => (i.Kind, i.Title)));
    }

    [Fact]
    public async Task A_shared_file_is_sent_in_the_chat_the_person_chooses()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, chat, _, mark, marks) = await ChatAppAsync(web);
        await using var _1 = app;
        using var _2 = marks;
        await marks.SetUpAsync();
        await chat.StartAsync(Ct);
        await chat.SetUpAsync(ChatPassword, false, Ct);
        var id = await chat.CreateAsync("direct", null, [mark.Id], (await chat.ChoicesAsync(Ct)).People, cancellationToken: Ct);
        await app.Services.GetRequiredService<MobileSession>().Client!.CreateScheduleAsync(new NewScheduleRequest(DateOnly.FromDateTime(DateTime.Today).AddDays(3), "Morning service"), Ct);

        // Files a schedule cannot show: only the chats are offered.
        phone.ShareWithCantibeam(
            new PickedFile("chords.txt", "text/plain", "Amazing grace in G"u8.ToArray()),
            new PickedFile("words.txt", "text/plain", "Amazing grace"u8.ToArray()));
        var page = app.Render<Share>();
        Wait(page, "chords.txt");
        Wait(page, "These files can go to a chat.");
        Wait(page, "Mark Member");
        Assert.DoesNotContain("Morning service", page.Markup, StringComparison.Ordinal);
        Set(page, "#share-text", " For Sunday ");

        page.WaitForAssertion(() => page.FindAll("button.row").First(b => b.TextContent.Contains("Mark Member", StringComparison.Ordinal)).Click());
        WaitAt(app, page, $"/chat/{id}");
        // Mark's phone reads the message that carries the file, and opens the file with the key in it.
        var key = (await marks.KeyAsync(id))!;
        // Both files came, in the order they were shared; the message goes with the first.
        var sent = (await marks.Chat.MessagesAsync(id, cancellationToken: Ct)).Messages.Where(m => m.Kind == "text").OrderBy(m => m.Seq)
            .Select(m => ChatCrypto.Decrypt(key, id, m)!).ToList();
        Assert.Equal([("For Sunday", "chords.txt", "text/plain"), ("", "words.txt", "text/plain")], sent.Select(c => (c.Text, c.File!.Name, c.File.Type)));
    }

    [Fact]
    public async Task A_shared_file_that_cannot_be_used_says_so_and_a_second_one_takes_its_place()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, session) = await LinkedAsync(web);
        await using var _1 = app;
        var id = (await session.Client!.CreateScheduleAsync(new NewScheduleRequest(DateOnly.FromDateTime(DateTime.Today).AddDays(3), "Morning service"), Ct)).Id;

        // The phone could not read it, or it was too large to take.
        phone.ShareWithCantibeam(new PickedFile("film.mp4", "video/mp4", []));
        app.Services.GetRequiredService<NavigationManager>().NavigateTo("share?n=1");
        var page = app.Render<Share>();
        Wait(page, "These files could not be read, or they are too large to share.");
        Assert.Empty(page.FindAll("button.row"));

        // Another file while the page is open: it joins the list.
        phone.ShareWithCantibeam(new PickedFile("stage.png", "image/png", SmallPng));
        app.Services.GetRequiredService<NavigationManager>().NavigateTo("share?n=2");
        Wait(page, "stage.png");
        Wait(page, "Morning service");

        // Someone is editing the schedule on the portal: the reason shows, and the file stays to try again.
        var owner = await OwnerAsync(web);
        await WithAsync<Cantibeam.Portal.Services.Planning.ScheduleService, object?>(web, async s => await s.AcquireLockAsync(owner.Id, id, Ct));
        page.WaitForAssertion(() => page.FindAll("button.row").First(b => b.TextContent.Contains("Morning service", StringComparison.Ordinal)).Click());
        Wait(page, "You are editing this schedule on the portal.");
        await WithAsync<Cantibeam.Portal.Services.Planning.ScheduleService, object?>(web, async s =>
        {
            await s.ReleaseLockAsync(owner.Id, id, Ct);
            return null;
        });
        page.WaitForAssertion(() => page.FindAll("button.row").First(b => b.TextContent.Contains("Morning service", StringComparison.Ordinal)).Click());
        WaitAt(app, page, $"/schedules/{id}");
    }
}
