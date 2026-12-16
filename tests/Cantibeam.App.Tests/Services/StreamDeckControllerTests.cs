using Avalonia.Threading;
using Cantibeam.App.Services.StreamDeck;
using Cantibeam.App.Tests.ViewModels;
using Cantibeam.Core.Schedules;
using SkiaSharp;

namespace Cantibeam.App.Tests.Services;

/// <summary>A Stream Deck plugged into the computer, used by Cantibeam without the Elgato software.</summary>
public sealed class StreamDeckControllerTests
{
    private static (MainHarness H, StreamDeckController Controller, FakeStreamDeck Deck) Connected(MainHarness h)
    {
        var deck = new FakeStreamDeck();
        h.StreamDecks.Plugged.Enqueue(deck);
        h.Settings.StreamDeckEnabled = true;
        var controller = h.Composition.Get<StreamDeckController>();
        controller.Apply();
        return (h, controller, deck);
    }

    [Fact]
    public Task Keys_run_their_action_and_show_the_live_state() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.InsertItem(new SongItem(new Core.Songs.Song { Title = "Psalm 42", Lyrics = "Verse 1\nOne\n\nChorus\nRefrain" }), 0);
        vm.InsertItem(new TextItem("Notices", "Coffee"), 1);
        h.Settings.StreamDeckBrightness = 5;
        h.Settings.StreamDeckKeys = ["next-item", "black", "section:C", "message:Two minutes", "clear-message", "item:2", "logo", "hide", "clear", "previous-item", "next", "previous"];
        var (_, controller, deck) = Connected(h);
        Assert.Equal(StreamDeckTone.Dim, controller.Faces[6].Tone);
        var logo = Path.Combine(h.Data.Root, "logo.png");
        await File.WriteAllBytesAsync(logo, [1], TestContext.Current.CancellationToken);
        h.Settings.LogoPath = logo;
        controller.Apply();

        Assert.True(controller.IsConnected);
        Assert.Equal(10, deck.Brightness);
        Assert.Equal(15, deck.Images.Count);
        Assert.Equal("Stream Deck: Stream Deck", vm.StreamDeckStatus);
        Assert.Equal(StreamDeckTone.Normal, controller.Faces[5].Tone);
        Assert.Equal("Notices", controller.Faces[5].Label);
        Assert.Equal(StreamDeckTone.Dim, controller.Faces[2].Tone);
        Assert.Equal(StreamDeckTone.Dim, controller.Faces[8].Tone);

        deck.Press(0);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Psalm 42", vm.Live.Item?.Title);
        Assert.Equal(StreamDeckTone.Normal, controller.Faces[2].Tone);
        deck.Press(2);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Chorus", vm.Live.CurrentSlide?.Label);
        deck.Press(11);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Verse 1", vm.Live.CurrentSlide?.Label);
        deck.Press(10);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Chorus", vm.Live.CurrentSlide?.Label);

        var sent = deck.ImagesSent;
        deck.Press(1);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.LiveControl.IsBlack);
        Assert.Equal(StreamDeckTone.Black, controller.Faces[1].Tone);
        Assert.True(deck.ImagesSent > sent);
        deck.Press(6);
        deck.Press(7);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(StreamDeckTone.Logo, controller.Faces[6].Tone);
        Assert.Equal(StreamDeckTone.Warning, controller.Faces[7].Tone);

        deck.Press(3);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Two minutes", vm.Stage.Message);
        Assert.Equal(StreamDeckTone.Warning, controller.Faces[3].Tone);
        Assert.Equal(StreamDeckTone.Warning, controller.Faces[4].Tone);
        deck.Press(4);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(string.Empty, vm.Stage.Message);

        deck.Press(5);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Notices", vm.Live.Item?.Title);
        Assert.Equal(StreamDeckTone.Live, controller.Faces[5].Tone);
        deck.Press(9);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Psalm 42", vm.Live.Item?.Title);
        deck.Press(8);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(vm.Live.Item);

        // Keys past the layout, and keys of a deck no longer in use, do nothing.
        deck.Press(14);
        deck.Press(99);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(vm.Live.Item);

        // Removing an item darkens its key.
        vm.ScheduleItems.RemoveAt(1);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(StreamDeckTone.Dim, controller.Faces[5].Tone);
        controller.Dispose();
        Assert.True(deck.Disposed);
    });

    [Fact]
    public Task An_unplugged_deck_is_looked_for_again_and_turning_it_off_lets_go() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        h.Settings.StreamDeckEnabled = true;
        var controller = h.Composition.Get<StreamDeckController>();
        controller.Apply();
        Assert.False(controller.IsConnected);
        Assert.Equal("Stream Deck: not found", h.Vm.StreamDeckStatus);

        var deck = new FakeStreamDeck(StreamDeckModel.Find(0x006C));
        h.StreamDecks.Plugged.Enqueue(deck);
        controller.Apply();
        Assert.True(controller.IsConnected);
        Assert.Equal("Stream Deck: Stream Deck XL", h.Vm.StreamDeckStatus);
        Assert.Equal(32, controller.Faces.Count);

        deck.Unplug();
        Dispatcher.UIThread.RunJobs();
        Assert.False(controller.IsConnected);
        Assert.True(deck.Disposed);
        Assert.Equal("Stream Deck: not found", h.Vm.StreamDeckStatus);
        deck.Unplug();
        Dispatcher.UIThread.RunJobs();

        var second = new FakeStreamDeck();
        h.StreamDecks.Plugged.Enqueue(second);
        controller.Apply();
        Assert.True(controller.IsConnected);

        // Options applied: the new layout shows at once.
        h.Settings.StreamDeckKeys = ["logo", "background", "notices"];
        h.Settings.StreamDeckBrightness = 100;
        controller.Apply();
        Assert.Equal(100, second.Brightness);
        Assert.Equal(StreamDeckIcon.Logo, controller.Faces[0].Icon);
        Assert.Equal(StreamDeckIcon.HideBackground, controller.Faces[1].Icon);
        second.Press(1);
        second.Press(2);
        Dispatcher.UIThread.RunJobs();
        Assert.True(h.Vm.LiveControl.IsBackgroundHidden);
        Assert.True(h.Vm.LiveControl.AreNoticesHidden);
        Assert.Equal(StreamDeckTone.Warning, controller.Faces[1].Tone);
        Assert.Equal(StreamDeckTone.Warning, controller.Faces[2].Tone);

        h.Settings.StreamDeckEnabled = false;
        controller.Apply();
        Assert.False(controller.IsConnected);
        Assert.True(second.Disposed);
        Assert.Equal(string.Empty, h.Vm.StreamDeckStatus);
        var searches = h.StreamDecks.Searches;
        controller.Apply();
        Assert.Equal(searches, h.StreamDecks.Searches);
    });

    [Fact]
    public void Faces_render_as_jpeg_pictures_of_the_key_size()
    {
        string[] labels = ["", "Next", "A long label that needs to wrap over more than two lines on a key"];
        foreach (var icon in Enum.GetValues<StreamDeckIcon>())
        {
            foreach (var tone in Enum.GetValues<StreamDeckTone>())
            {
                var jpeg = new StreamDeckFace(icon, labels[(int)icon % labels.Length], null, tone).Render(72);
                using var bitmap = SKBitmap.Decode(jpeg);
                Assert.Equal(72, bitmap.Width);
            }
        }

        using var big = SKBitmap.Decode(new StreamDeckFace(StreamDeckIcon.None, "Psalm 42", "12345678901", StreamDeckTone.Live).Render(96));
        Assert.Equal(96, big.Height);
        Assert.Equal(StreamDeckModel.Supported[0], StreamDeckModel.Find(0x006D));
        Assert.Null(StreamDeckModel.Find(0x0060));
    }
}
