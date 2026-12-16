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

    public Task SearchAsync() => RunAsync(async id =>
    {
        Songs = await songs.SearchAsync(id, Query).ConfigureAwait(false);
        Total = Songs.Count < SongLibraryService.SearchLimit ? Songs.Count : await songs.CountAsync(id, Query).ConfigureAwait(false);
    });
}
