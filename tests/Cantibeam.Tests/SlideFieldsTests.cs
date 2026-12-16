using Cantibeam.Core.Schedules;

namespace Cantibeam.Tests;

public class SlideFieldsTests
{
    private static string? Values(string field) => field switch
    {
        SlideFields.Clock => "10:15",
        SlideFields.Item => "2:00",
        SlideFields.Stopwatch => "0:42",
        _ => null,
    };

    [Fact]
    public void Placeholders_are_filled_in_and_unknown_braces_stay()
    {
        Assert.Equal("It is 10:15, item 2:00, watch 0:42", SlideFields.Expand("It is {clock}, item {ITEM}, watch {stopwatch}", Values));
        Assert.Equal("Service {service}", SlideFields.Expand("Service {service}", Values));
        Assert.Equal("{name} stays", SlideFields.Expand("{name} stays", Values));
        Assert.False(SlideFields.HasField("{name}"));
        Assert.False(SlideFields.HasField(null));
        Assert.True(SlideFields.HasField("Now {Clock}"));
    }

    [Fact]
    public void An_announcement_puts_its_title_line_and_link_on_every_slide()
    {
        var item = new TextItem("Youth", "Friday\n\nSaturday") { Heading = " Youth weekend ", Link = " https://example.org " };
        var slides = item.BuildSlides(new SlideOptions());
        Assert.Equal(2, slides.Count);
        Assert.All(slides, s => Assert.Equal(("Youth weekend", "https://example.org"), (s.Heading, s.QrLink)));

        // A title or a link alone still makes one slide; nothing at all makes none.
        var titleOnly = Assert.Single(new TextItem("Youth", " ") { Heading = "Youth weekend" }.BuildSlides(new SlideOptions()));
        Assert.Empty(titleOnly.Lines);
        Assert.Null(titleOnly.QrLink);
        Assert.Single(new TextItem("Youth", string.Empty) { Link = "x" }.BuildSlides(new SlideOptions()));
        Assert.Empty(new TextItem("Youth", string.Empty) { Heading = " ", Link = " " }.BuildSlides(new SlideOptions()));
    }

    [Fact]
    public void A_slide_is_only_copied_when_it_has_placeholders()
    {
        var plain = new Slide { Lines = ["Amazing grace"] };
        Assert.False(SlideFields.HasFields(plain));
        Assert.False(SlideFields.HasFields(null));
        Assert.Same(plain, SlideFields.Expand(plain, Values));

        var timed = new Slide { Lines = ["Starts at {clock}"], TranslationLines = ["Om {clock}"], FooterLines = ["{stopwatch}"] };
        Assert.True(SlideFields.HasFields(timed));
        Assert.True(SlideFields.HasFields(new Slide { FooterLines = ["{item}"] }));
        var shown = SlideFields.Expand(timed, Values);
        Assert.Equal(["Starts at 10:15"], shown.Lines);
        Assert.Equal(["Om 10:15"], shown.TranslationLines);
        Assert.Equal(["0:42"], shown.FooterLines);
    }
}
