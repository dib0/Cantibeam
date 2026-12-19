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

    /// <summary>A third Bible; offered once there is a second.</summary>
    [ObservableProperty]
    public partial SecondBibleOption? ThirdBible { get; set; }

    /// <summary>A fourth Bible; offered once there is a third.</summary>
    [ObservableProperty]
    public partial SecondBibleOption? FourthBible { get; set; }

    public bool HasSecondBible => SecondBible?.Bible is not null;

    public bool HasThirdBible => HasSecondBible && ThirdBible?.Bible is not null;

    /// <summary>The names of the third and fourth Bible, to remember.</summary>
    public IReadOnlyList<string> MoreBibles => [.. new[] { ThirdBible, FourthBible }.Select(o => o?.Bible?.Name).OfType<string>()];

    // Those shown beside the first.
    private Bible?[] Others => [SecondBible?.Bible, HasSecondBible ? ThirdBible?.Bible : null, HasThirdBible ? FourthBible?.Bible : null];

    /// <summary>The text being fetched from an online Bible (tests wait for it).</summary>
    public Task Fetched { get; private set; } = Task.CompletedTask;

    private readonly Debouncer _fetch = new(TimeSpan.FromMilliseconds(400));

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

    public void SetBibles(IEnumerable<Bible> bibles, string? preferred, string? secondPreferred = null, IReadOnlyList<string>? more = null)
    {
        var current = SelectedBible?.Name ?? preferred;
        var second = SecondBible is null ? secondPreferred : SecondBible.Bible?.Name;
        var third = ThirdBible is null ? more?.ElementAtOrDefault(0) : ThirdBible.Bible?.Name;
        var fourth = FourthBible is null ? more?.ElementAtOrDefault(1) : FourthBible.Bible?.Name;
        Bibles.Clear();
        SecondBibles.Clear();
        SecondBibles.Add(new SecondBibleOption(null));
        foreach (var bible in bibles)
        {
            Bibles.Add(bible);
            SecondBibles.Add(new SecondBibleOption(bible));
        }

        SelectedBible = Bibles.FirstOrDefault(b => string.Equals(b.Name, current, StringComparison.OrdinalIgnoreCase)) ?? Bibles.FirstOrDefault();
        SecondBible = Option(second);
        ThirdBible = Option(third);
        FourthBible = Option(fourth);

        SecondBibleOption Option(string? name) =>
            SecondBibles.FirstOrDefault(o => o.Bible is not null && string.Equals(o.Bible.Name, name, StringComparison.OrdinalIgnoreCase)) ?? SecondBibles[0];
    }

    partial void OnThirdBibleChanged(SecondBibleOption? value) => OnOthersChanged();

    partial void OnFourthBibleChanged(SecondBibleOption? value) => OnOthersChanged();

    private void OnOthersChanged()
    {
        OnPropertyChanged(nameof(HasSecondBible));
        OnPropertyChanged(nameof(HasThirdBible));
        Update();
    }

    partial void OnSecondBibleChanged(SecondBibleOption? value) => OnOthersChanged();

    partial void OnSelectedResultChanged(BibleSearchHit? value)
    {
        if (value is not null)
        {
            ReferenceText = value.Reference;
        }
    }

    partial void OnSelectedBibleChanged(Bible? value)
    {
        ShowBooks();
        Update();
    }

    private void ShowBooks()
    {
        Books.Clear();
        foreach (var book in SelectedBible?.Books ?? [])
        {
            Books.Add(book);
        }
    }

    // Text of an online Bible comes first, after a pause in typing; then the passage is shown as usual.
    private bool Fetch(Bible bible, BibleReference? reference)
    {
        // The other Bibles may name the book otherwise: they are asked by the first one's English name.
        var number = reference is null ? null : BibleReferenceParser.FindBook(bible, reference.BookText)?.Number;
        (Bible Bible, BibleReference? Reference)[] wanted =
        [
            (bible, reference),
            .. number is { } known and <= 66 ? Others.OfType<Bible>().Select(o => (o, (BibleReference?)(reference! with { BookText = o.GetBook(known)?.Name ?? BookNames.English(known) }))) : [],
        ];
        var missing = wanted.Where(w => w.Bible.Online?.Needs(w.Reference) == true).ToArray();
        if (missing.Length == 0)
        {
            return false;
        }

        StopSearch();
        PreviewText = Loc.T("Fetching the text from API.Bible...");
        Fetched = _fetch.RunAsync(async token =>
        {
            try
            {
                foreach (var (from, what) in missing)
                {
                    await from.Online!.LoadAsync(what, token);
                }
            }
            catch (OnlineBibleException ex)
            {
                if (!token.IsCancellationRequested)
                {
                    PreviewText = ex.Message;
                }

                return;
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            if (Books.Count == 0)
            {
                ShowBooks();
            }

            Update();
        });
        return true;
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

        var isReference = BibleReferenceParser.TryParse(ReferenceText, out var reference);
        if (Fetch(bible, isReference ? reference : null))
        {
            return;
        }

        if (!isReference)
        {
            PreviewText = string.IsNullOrWhiteSpace(ReferenceText) ? Loc.T("Type a reference, for example: John 3:16-18, or words to search for") : Loc.T("Not a valid reference yet.");
            Search(bible);
            return;
        }

        var passage = BiblePassageItem.Create(bible, reference, Others);
        if (passage is null)
        {
            PreviewText = Loc.T("Passage not found in this Bible.");
            Search(bible);
            return;
        }

        StopSearch();
        Passage = passage;
        var others = new[] { passage.SecondVerses }.Concat(passage.More.Select(m => m.Verses)).SelectMany(v => v).ToLookup(v => (v.Chapter, v.Verse), v => v.Text);
        PreviewText = string.Join(Environment.NewLine, passage.Verses.Select(v =>
            $"{v.Chapter}:{v.Verse}  {v.Text}" + string.Concat(others[(v.Chapter, v.Verse)].Select(other => $"{Environment.NewLine}      {other}"))))
            + (passage.Copyright.Length > 0 ? Environment.NewLine + Environment.NewLine + passage.Copyright : string.Empty);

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

        if (bible.Online is not null)
        {
            StopSearch();
            PreviewText = Loc.T("Words can only be searched in Bibles on this computer. Type a reference, for example: John 3:16-18.");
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

    public void Dispose()
    {
        _search.Dispose();
        _fetch.Dispose();
    }
}
