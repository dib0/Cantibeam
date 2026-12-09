using Cantibeam.App.ViewModels;
using Cantibeam.Core.Bible;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class BibleViewModelTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-bible-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private async Task<IReadOnlyList<Bible>> LoadAsync(params string[] names)
    {
        foreach (var name in names)
        {
            TestFiles.Bible(Path.Combine(_dir, name + ".xml"), name);
        }

        var library = new BibleLibrary();
        Assert.Empty(await library.LoadDirectoryAsync(_dir, TestContext.Current.CancellationToken));
        return library.Bibles;
    }

    [Fact]
    public Task Without_Bibles_it_explains_how_to_add_them() => UI.Run(() =>
    {
        var vm = new BibleViewModel();
        vm.SetBibles([], null);
        vm.ReferenceText = "John 3:16";
        Assert.Null(vm.SelectedBible);
        Assert.Null(vm.Passage);
        Assert.StartsWith("No Bibles installed", vm.PreviewText, StringComparison.Ordinal);
    });

    [Fact]
    public Task A_typed_reference_shows_the_passage_and_follows_in_the_browse_lists() => UI.Run(async () =>
    {
        var bibles = await LoadAsync("Alpha", "Beta");
        var vm = new BibleViewModel();
        vm.SetBibles(bibles, "beta");
        Assert.Equal("Beta", vm.SelectedBible?.Name);
        Assert.Equal(["John"], vm.Books.Select(b => b.Name));
        Assert.Equal("Type a reference, for example: John 3:16-18, or words to search for", vm.PreviewText);

        vm.ReferenceText = "John 3:16-17";
        Assert.NotNull(vm.Passage);
        Assert.Equal("3:16  For God so loved the world." + Environment.NewLine + "3:17  For God did not send his Son to condemn the world.", vm.PreviewText);
        Assert.Equal("John", vm.SelectedBook?.Name);
        Assert.Equal(3, vm.SelectedChapter);
        Assert.Equal([1, 2, 3], vm.Chapters);

        // Following the typed reference does not overwrite it.
        Assert.Equal("John 3:16-17", vm.ReferenceText);

        vm.ReferenceText = "John 3:";
        Assert.Null(vm.Passage);
        Assert.Equal("Not a valid reference yet.", vm.PreviewText);

        vm.ReferenceText = "John 9:1";
        Assert.Equal("Passage not found in this Bible.", vm.PreviewText);
    });

    [Fact]
    public Task Browsing_book_and_chapter_writes_the_reference() => UI.Run(async () =>
    {
        var bibles = await LoadAsync("Only");
        var vm = new BibleViewModel();
        vm.SetBibles(bibles, "missing");
        Assert.Equal("Only", vm.SelectedBible?.Name);

        vm.SelectedBook = vm.Books[0];
        Assert.Equal("John 1", vm.ReferenceText);
        Assert.Equal("1:1  In the beginning was the Word.", vm.PreviewText);

        vm.SelectedChapter = 2;
        Assert.Equal("John 2", vm.ReferenceText);
        Assert.NotNull(vm.Passage);

        // Reloading keeps the chosen Bible.
        vm.SetBibles(bibles, "other");
        Assert.Equal("Only", vm.SelectedBible?.Name);
    });

    [Fact]
    public Task Words_search_the_text_and_a_picked_verse_becomes_the_reference() => UI.Run(async () =>
    {
        var bibles = await LoadAsync("Alpha");
        using var vm = new BibleViewModel();
        vm.SetBibles(bibles, null);
        vm.ReferenceText = "world";
        await vm.SearchDone;
        Assert.True(vm.IsSearching);
        Assert.Equal(["John 3:16", "John 3:17"], vm.SearchResults.Select(h => h.Reference));
        Assert.Equal("Verses with “world”: 2", vm.PreviewText);

        vm.SelectedResult = vm.SearchResults[1];
        Assert.Equal("John 3:17", vm.ReferenceText);
        Assert.False(vm.IsSearching);
        Assert.Empty(vm.SearchResults);
        Assert.NotNull(vm.Passage);

        vm.ReferenceText = "dragons";
        await vm.SearchDone;
        Assert.Equal("No verses with “dragons”.", vm.PreviewText);
        Assert.Empty(vm.SearchResults);

        // Too short to search, and a newer search replaces an older one.
        vm.ReferenceText = "wo";
        Assert.False(vm.IsSearching);
        vm.ReferenceText = "condem";
        var first = vm.SearchDone;
        vm.ReferenceText = "condemned";
        await first;
        await vm.SearchDone;
        Assert.Equal(["John 3:18"], vm.SearchResults.Select(h => h.Reference)); // 3:17 has "condemn"
    });

    [Fact]
    public Task A_second_translation_shows_under_each_verse_and_goes_into_the_passage() => UI.Run(async () =>
    {
        var bibles = await LoadAsync("Alpha", "Beta");
        using var vm = new BibleViewModel();
        vm.SetBibles(bibles, "Alpha", "beta");
        Assert.Equal("Beta", vm.SecondBible?.Bible?.Name);
        Assert.Equal(["No second translation", "Alpha", "Beta"], vm.SecondBibles.Select(o => o.ToString()));

        vm.ReferenceText = "John 3:16";
        Assert.Equal("John 3:16 (Alpha / Beta)", vm.Passage!.Title);
        Assert.Equal("3:16  For God so loved the world." + Environment.NewLine + "      For God so loved the world.", vm.PreviewText);

        vm.SecondBible = vm.SecondBibles[0];
        Assert.Equal("John 3:16 (Alpha)", vm.Passage!.Title);

        // Reloading the Bibles keeps the choices made.
        vm.SecondBible = vm.SecondBibles[2];
        vm.SetBibles(bibles, "Beta", null);
        Assert.Equal("Alpha", vm.SelectedBible?.Name);
        Assert.Equal("Beta", vm.SecondBible?.Bible?.Name);
    });
}
