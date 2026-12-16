using Cantibeam.Core.Schedules;

namespace Cantibeam.Tests;

/// <summary>Ready-made announcements for the votum and greeting, the collection and the blessing.</summary>
public sealed class ReadyTextTests
{
    [Fact]
    public void Each_line_is_translated_and_a_blank_line_starts_a_new_slide()
    {
        var texts = ReadyTexts.All(t => "nl:" + t);
        Assert.Equal(["nl:Votum and greeting", "nl:Collection", "nl:Blessing"], texts.Select(t => t.Name));
        Assert.Equal("nl:Our help is in the name of the LORD, who made heaven and earth.\nnl:Psalm 124:8\n\nnl:Grace to you and peace from God our Father, and the Lord Jesus Christ.\nnl:Romans 1:7", texts[0].Text);
        Assert.Equal(2, new TextItem(texts[0].Name, texts[0].Text).BuildSlides(new SlideOptions()).Count);
    }

    [Fact]
    public void A_part_of_the_service_finds_its_ready_made_text()
    {
        Assert.Equal("Collection\nThank you for your gift.", ReadyTexts.For("Collection", t => t));
        Assert.Null(ReadyTexts.For("Sermon", t => t));
    }

    [Fact]
    public void The_standard_liturgy_uses_the_ready_made_texts()
    {
        var liturgy = ScheduleTemplates.StandardLiturgy(t => t);
        var items = liturgy.Items.Cast<TextItem>().GroupBy(i => i.Name).ToDictionary(g => g.Key, g => g.First().Text); // "Song" comes three times.
        Assert.StartsWith("Our help is in the name of the LORD", items["Votum and greeting"], StringComparison.Ordinal);
        Assert.EndsWith("Numbers 6:24-26", items["Blessing"], StringComparison.Ordinal);
        Assert.Equal("Sermon", items["Sermon"]);
    }
}
