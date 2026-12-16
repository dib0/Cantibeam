using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Library;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>The song library: search by title, author, CCLI number or words.</summary>
public sealed partial class SongsViewModel(CurrentUser user, SongLibraryService songs) : ViewModelBase(user)
{
    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<SongListItem> Songs { get; set; } = [];

    /// <summary>How many songs match in all; more than <see cref="Songs"/> holds when the search hit its limit.</summary>
    [ObservableProperty]
    public partial int Total { get; set; }

    /// <summary>When the songs in <see cref="Songs"/> were last used in a service; songs never used are not in it.</summary>
    [ObservableProperty]
    public partial IReadOnlyDictionary<Guid, DateTimeOffset> LastUsed { get; set; } = new Dictionary<Guid, DateTimeOffset>();

    public Task SearchAsync() => RunAsync(async id =>
    {
        Songs = await songs.SearchAsync(id, Query).ConfigureAwait(false);
        LastUsed = await songs.LastUsedAsync(id, [.. Songs.Select(s => s.Id)]).ConfigureAwait(false);
        Total = Songs.Count < SongLibraryService.SearchLimit ? Songs.Count : await songs.CountAsync(id, Query).ConfigureAwait(false);
    });
}
