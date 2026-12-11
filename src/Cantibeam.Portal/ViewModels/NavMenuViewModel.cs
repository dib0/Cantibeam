using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Planning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>The main menu: the number of unread notes.</summary>
public sealed partial class NavMenuViewModel(CurrentUser user, NoteService notes) : ViewModelBase(user)
{
    [ObservableProperty]
    public partial int UnreadNotes { get; set; }

    public Task InitializeAsync() => RunAsync(async id => UnreadNotes = await notes.UnreadCountAsync(id).ConfigureAwait(false));
}
