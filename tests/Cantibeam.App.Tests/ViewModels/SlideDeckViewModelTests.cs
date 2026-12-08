using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class SlideDeckViewModelTests
{
    private static Slide[] Slides(int count) => [.. Enumerable.Range(1, count).Select(i => new Slide { Label = $"S{i}", Lines = [$"Line {i}"] })];

    [Fact]
    public void Load_selects_a_clamped_slide_and_reports_current_and_next()
    {
        var deck = new SlideDeckViewModel();
        var item = new TextItem("Welcome", "a");
        var changed = new List<string?>();
        deck.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        deck.Load(item, Slides(3), Theme.Default, 7);

        Assert.Same(item, deck.Item);
        Assert.Equal("Welcome", deck.Title);
        Assert.Same(Theme.Default, deck.Theme);
        Assert.Equal(2, deck.SelectedIndex);
        Assert.Equal("S3", deck.CurrentSlide?.Label);
        Assert.Null(deck.NextSlide);
        Assert.Contains(nameof(SlideDeckViewModel.Title), changed);

        deck.SelectedIndex = 0;
        Assert.Equal("S2", deck.NextSlide?.Label);
    }

    [Fact]
    public void Moving_stops_at_both_ends()
    {
        var deck = new SlideDeckViewModel();
        deck.Load(null, Slides(2), null, -5);
        Assert.Equal(0, deck.SelectedIndex);
        Assert.False(deck.MovePrevious());
        Assert.True(deck.MoveNext());
        Assert.Equal(1, deck.SelectedIndex);
        Assert.False(deck.MoveNext());
        Assert.True(deck.MovePrevious());
        Assert.Equal(0, deck.SelectedIndex);
    }

    [Fact]
    public void Clear_empties_the_deck()
    {
        var deck = new SlideDeckViewModel();
        deck.Load(new TextItem("x", "y"), Slides(2), Theme.Default);
        deck.Clear();
        Assert.Null(deck.Item);
        Assert.Null(deck.Theme);
        Assert.Empty(deck.Slides);
        Assert.Equal(-1, deck.SelectedIndex);
        Assert.Null(deck.CurrentSlide);
        Assert.Equal(string.Empty, deck.Title);

        // An empty deck has no next slide, even "before the first".
        Assert.Null(deck.NextSlide);
    }
}
