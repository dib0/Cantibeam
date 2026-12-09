using Cantibeam.App.Services;
using System.Collections.ObjectModel;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>A choice of second translation: a Bible, or none.</summary>
public sealed record SecondBibleOption(Bible? Bible)
{
    public override string ToString() => Bible?.Name ?? Loc.T("No second translation");
}

/// <summary>
/// Bible lookup: type a reference ("jn 3:16-18") or browse book and chapter; type words instead to search the
/// text. A second translation can be shown beside the first.
/// </summary>
public sealed partial class BibleViewModel : ViewModelBase, IDisposable
{
    private readonly Debouncer _search = new(TimeSpan.FromMilliseconds(250));

    public ObservableCollection<Bible> Bibles { get; } = [];

    /// <summary>The choices for <see cref="SecondBible"/>: none, then every Bible.</summary>
    public ObservableCollection<SecondBibleOption> SecondBibles { get; } = [];

    /// <summary>The translation shown beside the selected Bible; the option without a Bible for none.</summary>
    [ObservableProperty]
    public partial SecondBibleOption? SecondBible { get; set; }

    /// <summary>Verses that contain the typed words, when the text is not a reference.</summary>
    public ObservableCollection<BibleSearchHit> SearchResults { get; } = [];

    /// <summary>Whether the typed text is a search, so the results show instead of the passage.</summary>
    [ObservableProperty]
    public partial bool IsSearching { get; private set; }

    /// <summary>The verse picked from the search results: it becomes the reference.</summary>
    [ObservableProperty]
    public partial BibleSearchHit? SelectedResult { get; set; }

    /// <summary>The search running now (tests wait for it).</summary>
    public Task SearchDone { get; private set; } = Task.CompletedTask;

    public ObservableCollection<BibleBook> Books { get; } = [];

    public ObservableCollection<int> Chapters { get; } = [];

    [ObservableProperty]
    public partial Bible? SelectedBible { get; set; }

    [ObservableProperty]
    public partial BibleBook? SelectedBook { get; set; }

    [ObservableProperty]
    public partial int? SelectedChapter { get; set; }

    [ObservableProperty]
    public partial string ReferenceText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PreviewText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial BiblePassageItem? Passage { get; private set; }

    private bool _syncing;

    public void SetBibles(IEnumerable<Bible> bibles, string? preferred, string? secondPreferred = null)
    {
        var current = SelectedBible?.Name ?? preferred;
        var second = SecondBible is null ? secondPreferred : SecondBible.Bible?.Name;
        Bibles.Clear();
        SecondBibles.Clear();
        SecondBibles.Add(new SecondBibleOption(null));
        foreach (var bible in bibles)
        {
            Bibles.Add(bible);
            SecondBibles.Add(new SecondBibleOption(bible));
        }

        SelectedBible = Bibles.FirstOrDefault(b => string.Equals(b.Name, current, StringComparison.OrdinalIgnoreCase)) ?? Bibles.FirstOrDefault();
        SecondBible = SecondBibles.FirstOrDefault(o => o.Bible is not null && string.Equals(o.Bible.Name, second, StringComparison.OrdinalIgnoreCase)) ?? SecondBibles[0];
    }

    partial void OnSecondBibleChanged(SecondBibleOption? value) => Update();

    partial void OnSelectedResultChanged(BibleSearchHit? value)
    {
        if (value is not null)
        {
            ReferenceText = value.Reference;
        }
    }

    partial void OnSelectedBibleChanged(Bible? value)
    {
        Books.Clear();
        foreach (var book in value?.Books ?? [])
        {
            Books.Add(book);
        }

        Update();
    }

    partial void OnSelectedBookChanged(BibleBook? value)
    {
        Chapters.Clear();
        foreach (var chapter in value?.Chapters ?? [])
        {
            Chapters.Add(chapter.Number);
        }

        if (!_syncing && value is not null)
        {
            ReferenceText = $"{value.Name} 1";
        }
    }

    partial void OnSelectedChapterChanged(int? value)
    {
        if (!_syncing && value is int c && SelectedBook is { } book)
        {
            ReferenceText = $"{book.Name} {c}";
        }
    }

    partial void OnReferenceTextChanged(string value) => Update();

    private void Update()
    {
        Passage = null;
        if (SelectedBible is not { } bible)
        {
            PreviewText = Loc.T("No Bibles installed. Import from Quelea or copy Zefania XML files into the bibles folder.");
            return;
        }

        if (!BibleReferenceParser.TryParse(ReferenceText, out var reference))
        {
            PreviewText = string.IsNullOrWhiteSpace(ReferenceText) ? Loc.T("Type a reference, for example: John 3:16-18, or words to search for") : Loc.T("Not a valid reference yet.");
            Search(bible);
            return;
        }

        var passage = BiblePassageItem.Create(bible, reference, SecondBible?.Bible);
        if (passage is null)
        {
            PreviewText = Loc.T("Passage not found in this Bible.");
            Search(bible);
            return;
        }

        StopSearch();
        Passage = passage;
        var second = passage.SecondVerses.ToDictionary(v => (v.Chapter, v.Verse), v => v.Text);
        PreviewText = string.Join(Environment.NewLine, passage.Verses.Select(v =>
            $"{v.Chapter}:{v.Verse}  {v.Text}" + (second.TryGetValue((v.Chapter, v.Verse), out var other) ? $"{Environment.NewLine}      {other}" : string.Empty)));

        // Keep the browse lists in step with the typed reference, without feeding back.
        _syncing = true;
        try
        {
            var book = BibleReferenceParser.FindBook(bible, reference.BookText);
            SelectedBook = book;
            SelectedChapter = reference.Chapter;
        }
        finally
        {
            _syncing = false;
        }
    }

    // Words that are not a reference: look for them in the text, after a short pause in typing.
    private void Search(Bible bible)
    {
        var query = ReferenceText.Trim();
        if (!BibleSearch.IsSearchable(query))
        {
            StopSearch();
            return;
        }

        SearchDone = _search.RunAsync(async token =>
        {
            var hits = await Task.Run(() => BibleSearch.Find(bible, query, cancellationToken: token), token);
            if (token.IsCancellationRequested || !ReferenceEquals(bible, SelectedBible) || ReferenceText.Trim() != query)
            {
                return;
            }

            SearchResults.Clear();
            foreach (var hit in hits)
            {
                SearchResults.Add(hit);
            }

            IsSearching = true;
            PreviewText = hits.Count == 0 ? Loc.F("No verses with “{0}”.", query)
                : hits.Count >= 200 ? Loc.F("The first {0} verses with “{1}”. Type more words to find fewer.", hits.Count, query)
                : Loc.F("Verses with “{0}”: {1}", query, hits.Count);
        });
    }

    private void StopSearch()
    {
        _ = _search.RunAsync(_ => Task.CompletedTask);
        IsSearching = false;
        SearchResults.Clear();
    }

    public void Dispose() => _search.Dispose();
}
