using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class LiveControllerTests
{
    private static Slide[] Slides(params string[] texts) => [.. texts.Select(t => new Slide { Label = t, Lines = [t] })];

    [Fact]
    public Task Black_and_logo_exclude_each_other_and_going_live_ends_both() => UI.Run(() =>
    {
        using var live = new LiveController();
        Assert.False(live.IsLive);
        Assert.Equal("Nothing live", live.LiveStatus);

        live.IsBlack = true;
        live.IsLogoShown = true;
        Assert.False(live.IsBlack);
        live.IsBlack = true;
        Assert.False(live.IsLogoShown);
        Assert.Equal("Screen is black", live.LiveStatus);

        var item = new TextItem("Welcome", "a");
        live.Show(item, Slides("one", "two"), null, 1);
        Assert.True(live.IsLive);
        Assert.False(live.IsBlack);
        Assert.NotNull(live.LiveStartedAt);
        Assert.Equal("Live: Welcome  (2/2)", live.LiveStatus);
    });

    [Fact]
    public Task The_background_video_keeps_playing_from_one_item_to_the_next() => UI.Run(() =>
    {
        using var live = new LiveController();
        var theme = Core.Themes.Theme.Default with { BackgroundKind = Core.Themes.BackgroundKind.Video, BackgroundPath = Path.Combine(Path.GetTempPath(), "missing-motion.mp4") };

        // As the live slide list does: emptied, it sets the selection to none.
        live.Deck.Slides.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                live.Deck.SelectedIndex = -1;
            }
        };
        var seen = new List<string?>();
        live.Deck.PropertyChanged += (_, _) => seen.Add(live.BackgroundPlayback.CurrentPath);

        live.Show(new TextItem("First", "a"), Slides("one", "two"), theme, 0);
        seen.Clear();
        live.Show(new TextItem("Second", "b"), Slides("three"), theme, 0);

        Assert.Equal(theme.BackgroundPath, live.BackgroundPlayback.CurrentPath);
        Assert.All(seen, path => Assert.Equal(theme.BackgroundPath, path));

        // Taken off: the background stops.
        live.Clear(remember: false);
        Assert.Null(live.BackgroundPlayback.CurrentPath);
    });

    [Fact]
    public Task A_cleared_item_comes_back_while_it_is_still_in_the_schedule() => UI.Run(() =>
    {
        using var live = new LiveController();
        var item = new TextItem("Welcome", "a");
        var schedule = new List<ScheduleItem> { item };
        live.Show(item, Slides("one", "two"), null, 1);

        live.Clear(remember: true);
        Assert.False(live.IsLive);
        Assert.Same(item, live.ClearedItem);
        Assert.False(live.CanUndoClear([]));
        Assert.True(live.UndoClear(schedule));
        Assert.Equal(1, live.Deck.SelectedIndex);
        Assert.False(live.UndoClear(schedule));

        // Cleared without remembering (the item was removed), or something else went live: nothing to undo.
        live.Clear(remember: false);
        Assert.False(live.CanUndoClear(schedule));
        live.Show(item, Slides("one"), null, 0);
        live.Clear(remember: true);
        live.Show(new TextItem("Other", "b"), Slides("x"), null, 0);
        Assert.False(live.CanUndoClear(schedule));
    });
}
