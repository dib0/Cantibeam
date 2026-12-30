using Cantibeam.Core.Lyrics;

namespace Cantibeam.Tests;

/// <summary>The check of capitals and spelling: a standard word list, with a church's own words added.</summary>
public sealed class WordListTests
{
    private static string Fix(string text, string language) => new WordList(null, language).Correct(text).Text;

    [Theory]
    [InlineData("nl", "grote god, wij loven u", "grote God, wij loven U")]
    [InlineData("nl-BE", "jezus, uw naam", "Jezus, Uw naam")]
    [InlineData("nl", "de heilige   geest", "de Heilige Geest")]
    [InlineData("en", "i'm sure the lord is my god", "I'm sure the Lord is my God")]
    [InlineData("es", "o dios, señor jesús", "o Dios, Señor Jesús")]
    [InlineData("fr", "gloire à dieu, au saint-esprit", "gloire à Dieu, au Saint-Esprit")]
    [InlineData("de", "god's love (jesus)", "God's love (Jesus)")]
    // The short words of one language are ordinary words in another: "u" is "or" in Spanish.
    [InlineData("es", "siete u ocho, i cieli, lord", "siete u ocho, i cieli, Lord")]
    [InlineData("en", "wij loven u, i know", "wij loven u, I know")]
    [InlineData("nl", "wij loven u, i know", "wij loven U, i know")]
    public void Words_of_the_standard_list_get_their_capitals(string language, string written, string right)
    {
        Assert.Equal(right, Fix(written, language));
        Assert.Equal(right, Fix(right, language));
    }

    [Theory]
    [InlineData("goden en godheid, uwe, lords, christen")] // Only whole words.
    [InlineData("De HEER is mijn herder")] // Capitals on purpose stay.
    [InlineData("G       C   D\n")] // Chords.
    [InlineData("{i}cursief{/i} en {u}onderstreept{/u} {2x i}")] // Formatting and comments.
    [InlineData("[G]God is [u]goed")] // Chords in brackets.
    [InlineData("")]
    public void Other_text_stays_as_it_is(string text)
    {
        var (corrected, fixes) = new WordList(null, "nl").Correct(text);
        Assert.Equal(text, corrected);
        Assert.Empty(fixes);
    }

    [Fact]
    public void Lyrics_are_corrected_line_by_line_and_the_changes_are_counted()
    {
        var lyrics = "Verse 1\r\nG       C\r\ngrote god, wij loven u\r\n{i}heer{/i}, o [D]god\r\n\r\nChorus\njezus, JEZUS, Jezus";
        var (corrected, fixes) = new WordList(null, "nl").Correct(lyrics);
        Assert.Equal("Verse 1\r\nG       C\r\ngrote God, wij loven U\r\n{i}Heer{/i}, o [D]God\r\n\r\nChorus\nJezus, JEZUS, Jezus", corrected);
        Assert.Equal([new WordFix("god", "God", 2), new WordFix("heer", "Heer", 1), new WordFix("jezus", "Jezus", 1), new WordFix("u", "U", 1)], fixes);
        Assert.Equal((string.Empty, 0), (new WordList().Correct(null).Text, new WordList().Correct(null).Fixes.Count));
    }

    [Fact]
    public void A_church_adds_its_own_words_spellings_and_leaves_standard_words_out()
    {
        const string own = "Vader\r\n  Zoon van God \nhallelujah = halleluja\nJesus=Jezus\n-U\n- uw\n\n=\n= x\nx =\n...\nheer = HEER";
        var list = new WordList(own, "nl");
        Assert.Equal("onze Vader, de Zoon van God", list.Correct("onze vader, de zoon van god").Text);
        Assert.Equal("wij loven u en uw naam", list.Correct("wij loven u en uw naam").Text);

        // Another spelling keeps a capital at the start, and capitals in a line of capitals.
        Assert.Equal("Halleluja, halleluja, HALLELUJA", list.Correct("Hallelujah, hallelujah, HALLELUJAH").Text);
        Assert.Equal("Jezus Jezus", list.Correct("jesus Jesus").Text);
        Assert.Equal([new WordFix("jesus", "Jezus", 1), new WordFix("Jesus", "Jezus", 1)], list.Correct("jesus Jesus").Fixes);

        // A word of their own takes the place of the standard one, also when it is all capitals.
        Assert.Equal("de HEER, de HEER, de HEER", list.Correct("de heer, de Heer, de HEER").Text);

        Assert.Contains("Vader", list.Words);
        Assert.Contains("Zoon van God", list.Words);
        Assert.DoesNotContain("U", list.Words);
        Assert.DoesNotContain("Uw", list.Words);
        Assert.DoesNotContain("Heer", list.Words);
        Assert.Contains("God", list.Words);
        Assert.Equal(list.Words.Order(StringComparer.CurrentCultureIgnoreCase), list.Words);
    }

    [Theory]
    // A syllable of a word that is split over the notes is not the word.
    [InlineData("heer-lijk-heid, god-de-lijk", "heer-lijk-heid, god-de-lijk")]
    [InlineData("o saint-esprit - heer", "o Saint-Esprit - Heer")]
    // A chord in the middle of a word.
    [InlineData("vele u[D]ren, [G]u al[C]leen, u[D] alleen", "vele u[D]ren, [G]U al[C]leen, U[D] alleen")]
    // An accent that is written apart from its letter (text copied from a PDF) is part of the word.
    [InlineData("u\u0308ber u, jezus", "u\u0308ber U, Jezus")]
    // An own word without capitals keeps the capital it has at the start of a line, and a line of capitals.
    [InlineData("Halleluja, halleluja, HALLELUJA, Hallelujah, hallelujah", "Halleluja, halleluja, HALLELUJA, Halleluja, halleluja")]
    public void A_word_is_only_corrected_where_it_stands_alone(string written, string right)
    {
        var (text, fixes) = new WordList("halleluja\nhallelujah = halleluja", "nl").Correct(written);
        Assert.Equal(right, text);
        Assert.DoesNotContain(fixes, f => f.From == f.To);
    }

    [Fact]
    public void A_line_that_takes_too_long_to_read_is_left_as_it_is()
    {
        var absurd = new string('{', 400_000) + " god";
        Assert.Equal(absurd, new WordList().Correct(absurd).Text);
    }

    [Fact]
    public void The_standard_list_holds_each_word_once_and_only_words_that_are_always_meant()
    {
        foreach (var language in new[] { null, "nl", "en", "de", "fr", "es", "xx" })
        {
            var standard = WordList.StandardFor(language);
            Assert.Equal(standard.Count, standard.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(standard.Count, new WordList(null, language).Words.Count);
            foreach (var doubtful in new[] { "Hij", "Zijn", "Vader", "Here", "King", "He", "Zoon", "Geest" })
            {
                Assert.DoesNotContain(doubtful, standard, StringComparer.OrdinalIgnoreCase);
            }
        }

        // The short words belong to one language.
        Assert.Contains("U", WordList.StandardFor("nl"));
        Assert.Contains("I", WordList.StandardFor("EN-gb"));
        Assert.DoesNotContain("U", WordList.StandardFor("es"));
        Assert.DoesNotContain("I", WordList.StandardFor("nl"));
        Assert.Equal(WordList.StandardFor(null), WordList.StandardFor("de"));

        // A list with every standard word left out corrects nothing.
        var none = new WordList(string.Join('\n', WordList.StandardFor("nl").Select(w => "-" + w)), "nl");
        Assert.Empty(none.Words);
        Assert.Equal("god en jezus", none.Correct("god en jezus").Text);
    }
}
