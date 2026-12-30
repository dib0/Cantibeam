using Cantibeam.App.ViewModels;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Themes;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class SongEditorViewModelTests
{
    private static readonly Theme[] Themes = [Theme.Default with { Name = "Dark" }, Theme.Default with { Name = "Light" }];

    private static Song Sample() => new()
    {
        Id = 7,
        Title = "Grace",
        Author = "John",
        Lyrics = "Verse 1\nAmazing grace\nHow sweet\n\nChorus\nMy chains are gone",
        Ccli = "1",
        ThemeName = "Light",
        Translations = new Dictionary<string, string>(StringComparer.Ordinal) { ["Nederlands"] = "Vers 1\nGenade" },
    };

    private static AiConfig Ai(FakeAiServer server) => new(AiProvider.Custom, null, "test", server.OpenAiBase);

    [Fact]
    public Task Song_book_and_number_are_edited_with_suggestions() => UI.Run(() =>
    {
        var song = Sample();
        song.SongBook = "Opwekking";
        song.SongNumber = "733";
        var vm = new SongEditorViewModel(song, Themes, songBooks: ["Eigen bundel", "opwekking"]);
        Assert.Equal(("Opwekking", "733"), (vm.SongBook, vm.SongNumber));
        Assert.Equal(["Eigen bundel", "opwekking"], vm.SongBooks.Take(2));
        Assert.DoesNotContain("Opwekking", vm.SongBooks);
        Assert.Contains("Psalmen", vm.SongBooks);

        vm.SongBook = " Psalmen ";
        vm.SongNumber = " 42 ";
        Assert.Equal("Psalmen 42", vm.ToSong().Reference);
        Assert.Equal(("Psalmen", "42"), (vm.ToSong().SongBook, vm.ToSong().SongNumber));
    });

    [Fact]
    public Task Capitals_and_spelling_are_checked_against_the_word_list_and_undone() => UI.Run(() =>
    {
        var song = Sample();
        song.Title = "grote god";
        song.Lyrics = "Verse 1\nG       C\ngrote god, wij loven u\nonze vader, hallelujah";
        song.Translations["English"] = "Verse 1\nholy god, i praise the lord";
        var vm = new SongEditorViewModel(song, Themes, ownWords: "Vader\nhallelujah = halleluja", wordsLanguage: "nl");
        Assert.False(vm.UndoCorrectWordsCommand.CanExecute(null));

        vm.CorrectWordsCommand.Execute(null);
        Assert.Equal("grote God", vm.Title);
        Assert.Equal("Verse 1\nG       C\ngrote God, wij loven U\nonze Vader, halleluja", vm.Lyrics);
        Assert.Equal("Verse 1\nholy God, i praise the Lord", vm.Translations.Single(t => t.Language == "English").Lyrics);
        Assert.Equal("Corrected: god → God (3×), hallelujah → halleluja, lord → Lord, u → U, vader → Vader. Check the lyrics before you save.", vm.CorrectWordsStatus);
        Assert.True(vm.UndoCorrectWordsCommand.CanExecute(null));

        // Again there is nothing left to correct; the first correction can still be undone.
        vm.CorrectWordsCommand.Execute(null);
        Assert.Equal("Every word is written as in the word list.", vm.CorrectWordsStatus);
        vm.UndoCorrectWordsCommand.Execute(null);
        Assert.Equal(("grote god", song.Lyrics, "Verse 1\nholy god, i praise the lord"), (vm.Title, vm.Lyrics, vm.Translations.Single(t => t.Language == "English").Lyrics));
        Assert.Equal(string.Empty, vm.CorrectWordsStatus);
        Assert.False(vm.CanUndoCorrectWords);
        vm.UndoCorrectWordsCommand.Execute(null);
        Assert.Equal("grote god", vm.Title);

        // Many different words: the first eight are named.
        // The app's own language (English in the tests) decides which short words count: "I", and not the Dutch "U".
        var many = new SongEditorViewModel(new Song { Title = "T", Lyrics = "god heer jezus christus heiland messias i u lord christ" }, Themes);
        many.CorrectWordsCommand.Execute(null);
        Assert.EndsWith("lord → Lord, .... Check the lyrics before you save.", many.CorrectWordsStatus, StringComparison.Ordinal);
        Assert.Equal("God Heer Jezus Christus Heiland Messias I u Lord Christ", many.Lyrics);
    });

    [Fact]
    public Task Links_to_listen_are_edited_one_per_line_and_must_be_web_addresses() => UI.Run(() =>
    {
        var song = Sample();
        song.Links = "https://youtu.be/abc\nhttps://open.spotify.com/track/1";
        var vm = new SongEditorViewModel(song, Themes);
        Assert.Equal(["https://youtu.be/abc", "https://open.spotify.com/track/1"], vm.Links.Split(Environment.NewLine));
        Assert.Equal(string.Empty, vm.LinksProblem);
        Assert.True(vm.CanSave);

        // A line that is no web address is named, and the song cannot be saved with it.
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.Links = "https://youtu.be/abc\r\nsee YouTube";
        Assert.Equal("This is not a web address: see YouTube", vm.LinksProblem);
        Assert.False(vm.CanSave);
        Assert.Contains(nameof(vm.LinksProblem), changed);
        Assert.Contains(nameof(vm.CanSave), changed);

        vm.Links = " youtu.be/def \r\n\r\nhttps://vimeo.com/1";
        Assert.True(vm.CanSave);
        Assert.Equal("https://youtu.be/def\nhttps://vimeo.com/1", vm.ToSong().Links);
        vm.Links = string.Empty;
        Assert.Equal(string.Empty, vm.ToSong().Links);
    });

    [Fact]
    public Task Chords_typed_inline_are_not_projected_and_are_saved_as_a_chord_line() => UI.Run(() =>
    {
        var vm = new SongEditorViewModel(Sample(), Themes) { Lyrics = "Verse 1\n[G]Amazing [C]grace\n[Chorus] stays" };
        Assert.Equal(["Amazing grace", "[Chorus] stays"], vm.PreviewSlides[0].Lines);
        Assert.Equal("Verse 1\nG       C\nAmazing grace\n[Chorus] stays", vm.ToSong().Lyrics);
    });

    [Fact]
    public Task Editing_shows_a_preview_and_gives_back_a_trimmed_copy() => UI.Run(() =>
    {
        var song = Sample();
        var vm = new SongEditorViewModel(song, Themes);
        Assert.Equal(["(default)", "Dark", "Light"], vm.ThemeNames);
        Assert.Equal("Light", vm.ThemeName);
        Assert.Equal(2, vm.PreviewSlides.Count);
        Assert.Equal("Sections: 2, slides: 2. Sequence keys: V1 C", vm.SectionSummary);
        Assert.Equal("Nederlands", Assert.Single(vm.Translations).Language);
        Assert.False(vm.CanUseAi);
        Assert.False(vm.AutoTranslateCommand.CanExecute(null));
        Assert.False(vm.DetectSectionsCommand.CanExecute(null));
        Assert.Equal("Language", vm.AutoTranslateLanguageHint);
        Assert.Contains("Nederlands", vm.AutoTranslateLanguages);

        vm.Title = " ";
        Assert.False(vm.CanSave);
        vm.Title = " New title ";
        Assert.True(vm.CanSave);
        vm.Author = " Me ";
        vm.Lyrics = "Verse 1\r\nOne\r\n\r\nVerse 2\r\nTwo";
        vm.Sequence = " V2 V1 V2 ";
        Assert.Equal(3, vm.PreviewSlides.Count);
        vm.Ccli = " 22 ";
        vm.Copyright = " c ";
        vm.Year = " 1779 ";
        vm.Publisher = " p ";
        vm.Key = " G ";
        vm.Capo = " 2 ";
        vm.Notes = " notes ";
        vm.ThemeName = "(default)";
        vm.Translations.Add(new TranslationEntry { Language = " ", Lyrics = "dropped" });
        vm.Translations.Add(new TranslationEntry { Language = "Nederlands ", Lyrics = "second wins nothing" });

        var result = vm.ToSong();
        Assert.Equal(7, result.Id);
        Assert.Equal("New title", result.Title);
        Assert.Equal("Me", result.Author);
        Assert.Equal("Verse 1\nOne\n\nVerse 2\nTwo", result.Lyrics);
        Assert.Equal("V2 V1 V2", result.Sequence);
        Assert.Equal(("22", "c", "1779", "p", "G", "2", " notes "), (result.Ccli, result.Copyright, result.Year, result.Publisher, result.Key, result.Capo, result.Notes));
        Assert.Null(result.ThemeName);
        Assert.Equal("Vers 1\nGenade", Assert.Single(result.Translations).Value);
        Assert.Equal("Grace", song.Title);

        vm.Lyrics = "Just words";
        Assert.Equal("Sections: 1, slides: 1", vm.SectionSummary);
    });

    [Fact]
    public Task Auto_translate_adds_or_replaces_a_translation() => UI.Run(async () =>
    {
        using var server = new FakeAiServer(
            FakeAiServer.OpenAiText("```\nVerse 1\nGracia\n\nChorus\nCadenas\n```"),
            FakeAiServer.OpenAiText("Vers 1\nGenade nieuw\n\nChorus\nKetenen"),
            FakeAiServer.OpenAiText("Sorry, I cannot do that."));
        var vm = new SongEditorViewModel(Sample(), Themes, Ai(server), "Into {language}: {title} by {author}");
        Assert.True(vm.CanUseAi);
        Assert.False(vm.AutoTranslateCommand.CanExecute(null));

        vm.AutoTranslateLanguage = " Español ";
        await vm.AutoTranslateCommand.ExecuteAsync(null);
        Assert.Equal("Verse 1\nGracia\n\nChorus\nCadenas", vm.Translations.Single(t => t.Language == "Español").Lyrics);
        Assert.Equal("Translated into Español. Check the translation before you use it.", vm.AutoTranslateStatus);
        Assert.False(vm.AutoTranslateFailed);
        Assert.Contains(": Grace by John", server.Requests[0].Body, StringComparison.Ordinal);

        vm.AutoTranslateLanguage = "nederlands";
        await vm.AutoTranslateCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Translations.Count);
        Assert.Equal("Vers 1\nGenade nieuw\n\nChorus\nKetenen", vm.Translations[0].Lyrics);

        await vm.AutoTranslateCommand.ExecuteAsync(null);
        Assert.True(vm.AutoTranslateFailed);
        Assert.StartsWith("The translation lost the song's sections", vm.AutoTranslateStatus, StringComparison.Ordinal);
    });

    [Fact]
    public Task Auto_translate_and_detect_sections_can_be_stopped() => UI.Run(async () =>
    {
        // Nobody answers on this port in time: the request waits until cancelled.
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var vm = new SongEditorViewModel(Sample(), Themes, new AiConfig(AiProvider.Custom, null, "test", new Uri($"http://127.0.0.1:{port}/v1")));
        vm.AutoTranslateLanguage = "Deutsch";
        var translating = vm.AutoTranslateCommand.ExecuteAsync(null);
        Assert.Equal("Translating into Deutsch...", vm.AutoTranslateStatus);
        vm.AutoTranslateCancelCommand.Execute(null);
        await translating;
        Assert.Equal("Translation stopped.", vm.AutoTranslateStatus);

        var detecting = vm.DetectSectionsCommand.ExecuteAsync(null);
        Assert.Equal("Detecting sections...", vm.DetectSectionsStatus);
        vm.DetectSectionsCancelCommand.Execute(null);
        await detecting;
        Assert.Equal("Stopped.", vm.DetectSectionsStatus);
        Assert.False(vm.CanUndoDetectSections);
    });

    [Fact]
    public Task Detected_sections_can_be_undone() => UI.Run(async () =>
    {
        using var server = new FakeAiServer(
            FakeAiServer.OpenAiText("""{"sections":[{"start":1,"title":"Verse 1"},{"start":3,"title":"Chorus"}],"sequence":"V1 C V1 X"}"""),
            FakeAiServer.OpenAiText("""{"sections":[{"start":1,"title":"Verse 1"}]}"""),
            FakeAiServer.OpenAiText("not json"));
        var song = Sample();
        song.Lyrics = "Amazing grace\nHow sweet\n\nMy chains are gone";
        var vm = new SongEditorViewModel(song, Themes, Ai(server));
        Assert.False(vm.UndoDetectSectionsCommand.CanExecute(null));

        await vm.DetectSectionsCommand.ExecuteAsync(null);
        Assert.Equal("Verse 1\nAmazing grace\nHow sweet\n\nChorus\nMy chains are gone", vm.Lyrics);
        Assert.Equal("V1 C V1", vm.Sequence);
        Assert.Equal("Sections found: 2. The sequence is now V1 C V1. Check them before you save.", vm.DetectSectionsStatus);
        Assert.True(vm.UndoDetectSectionsCommand.CanExecute(null));

        vm.UndoDetectSectionsCommand.Execute(null);
        Assert.Equal("Amazing grace\nHow sweet\n\nMy chains are gone", vm.Lyrics);
        Assert.Equal(string.Empty, vm.Sequence);
        Assert.Equal("The lyrics are back as they were.", vm.DetectSectionsStatus);
        Assert.False(vm.CanUndoDetectSections);

        await vm.DetectSectionsCommand.ExecuteAsync(null);
        Assert.Equal("Sections found: 1. Check them before you save.", vm.DetectSectionsStatus);

        await vm.DetectSectionsCommand.ExecuteAsync(null);
        Assert.Equal("The AI service's answer could not be read.", vm.DetectSectionsStatus);
    });

    private static string Lines(params string[] lines) => string.Join('\n', lines);

    [Fact]
    public Task Reformat_lays_out_lyrics_and_translations_and_can_be_undone() => UI.Run(() =>
    {
        var song = Sample();
        song.Lyrics = Lines("Grace", "Verse 1", "Amazing grace", "", "How sweet", "the sound", "Chorus", "My chains are gone");
        song.Translations = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Nederlands"] = Lines("Genade", "Vers 1", "Genade", "", "Hoe zoet", "het geluid", "Chorus", "Mijn ketens"),
        };
        var vm = new SongEditorViewModel(song, Themes);
        Assert.Equal([2, 3, 4, 5], vm.ReformatLineCounts);
        Assert.Equal(2, vm.ReformatLines);
        Assert.False(vm.UndoReformatCommand.CanExecute(null));

        vm.ReformatWithTitle = true;
        vm.ReformatCommand.Execute(null);
        Assert.Equal(Lines("Grace", "", "Verse 1", "Amazing grace", "How sweet", "", "the sound", "", "Chorus", "My chains are gone"), vm.Lyrics);
        Assert.Equal(Lines("Genade", "", "Vers 1", "Genade", "Hoe zoet", "", "het geluid", "", "Chorus", "Mijn ketens"), vm.Translations[0].Lyrics);
        Assert.Equal("Reformatted, with the translations (1). Check them before you save.", vm.ReformatStatus);
        Assert.Equal(["Part 1", "Verse 1 (1/2)", "Verse 1 (2/2)", "Chorus"], vm.PreviewSlides.Select(s => s.Label));
        Assert.True(vm.UndoReformatCommand.CanExecute(null));

        vm.UndoReformatCommand.Execute(null);
        Assert.Equal(song.Lyrics, vm.Lyrics);
        Assert.Equal(song.Translations["Nederlands"], vm.Translations[0].Lyrics);
        Assert.Equal("The lyrics are back as they were.", vm.ReformatStatus);
        Assert.False(vm.CanUndoReformat);

        vm.Translations.Clear();
        vm.ReformatWithTitle = false;
        vm.ReformatLines = 3;
        vm.ReformatCommand.Execute(null);
        Assert.Equal(Lines("Grace", "", "Verse 1", "Amazing grace", "How sweet", "the sound", "", "Chorus", "My chains are gone"), vm.Lyrics);
        Assert.Equal("Reformatted. Check the lyrics before you save.", vm.ReformatStatus);
    });
}
