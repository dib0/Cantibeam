using Cantibeam.App.Services;
using System.Collections.ObjectModel;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>Bible lookup: type a reference ("jn 3:16-18") or browse book and chapter.</summary>
public sealed partial class BibleViewModel : ViewModelBase
{
    public ObservableCollection<Bible> Bibles { get; } = [];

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

    public void SetBibles(IEnumerable<Bible> bibles, string? preferred)
    {
        var current = SelectedBible?.Name ?? preferred;
        Bibles.Clear();
        foreach (var bible in bibles)
        {
            Bibles.Add(bible);
        }

        SelectedBible = Bibles.FirstOrDefault(b => string.Equals(b.Name, current, StringComparison.OrdinalIgnoreCase)) ?? Bibles.FirstOrDefault();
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
            PreviewText = string.IsNullOrWhiteSpace(ReferenceText) ? Loc.T("Type a reference, for example: John 3:16-18") : Loc.T("Not a valid reference yet.");
            return;
        }

        var passage = BiblePassageItem.Create(bible, reference);
        if (passage is null)
        {
            PreviewText = Loc.T("Passage not found in this Bible.");
            return;
        }

        Passage = passage;
        PreviewText = string.Join(Environment.NewLine, passage.Verses.Select(v => $"{v.Chapter}:{v.Verse}  {v.Text}"));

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
}
