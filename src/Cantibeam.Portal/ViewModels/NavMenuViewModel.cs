using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Chat;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>The main menu: the number of unread notes and of unread chat messages.</summary>
public sealed partial class NavMenuViewModel(CurrentUser user, NoteService notes, ChatService chat, OrganisationService organisations) : ViewModelBase(user)
{
    [ObservableProperty]
    public partial int UnreadNotes { get; set; }

    [ObservableProperty]
    public partial int UnreadChats { get; set; }

    /// <summary>The organisation, for its name and logo in the menu bar.</summary>
    [ObservableProperty]
    public partial OrganisationView? Organisation { get; set; }

    public Task InitializeAsync() => RunAsync(async id =>
    {
        Organisation = await organisations.GetAsync(id).ConfigureAwait(false);
        UnreadNotes = await notes.UnreadCountAsync(id).ConfigureAwait(false);
        UnreadChats = await chat.UnreadAsync(id).ConfigureAwait(false);
    });
}
