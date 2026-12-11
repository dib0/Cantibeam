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

    public Task SearchAsync() => RunAsync(async id => Songs = await songs.SearchAsync(id, Query).ConfigureAwait(false));
}
