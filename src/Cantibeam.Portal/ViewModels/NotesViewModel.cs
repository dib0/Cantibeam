using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>Notes to each other or to yourself, optionally about a schedule.</summary>
public sealed partial class NotesViewModel(CurrentUser user, NoteService notes, MemberService members, ScheduleService schedules) : ViewModelBase(user)
{
    [ObservableProperty]
    public partial IReadOnlyList<NoteView> Notes { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<MemberView> Members { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ScheduleListItem> Schedules { get; set; } = [];

    [ObservableProperty]
    public partial Guid RecipientId { get; set; }

    [ObservableProperty]
    public partial Guid? ScheduleId { get; set; }

    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    /// <summary>Loads notes, the people to write to (yourself first) and the schedules to refer to.</summary>
    public Task LoadAsync() => RunAsync(async id =>
    {
        Notes = await notes.ListAsync(id).ConfigureAwait(false);
        Members = [.. (await members.ListAsync(id).ConfigureAwait(false)).OrderBy(m => m.Id != id).ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase)];
        Schedules = await schedules.ListAsync(id, null, null).ConfigureAwait(false);
        if (RecipientId == Guid.Empty)
        {
            RecipientId = id;
        }
    });

    /// <summary>The address of the notes page, for the e-mail that tells the recipient about a note.</summary>
    public Uri? Link { get; set; }

    public async Task SendAsync()
    {
        if (await RunAsync(id => notes.SendAsync(id, RecipientId, Text, ScheduleId, link: Link), "The note was sent.").ConfigureAwait(false))
        {
            Text = string.Empty;
            await RefreshAsync().ConfigureAwait(false);
        }
    }

    public async Task MarkReadAsync(Guid noteId)
    {
        if (await RunAsync(id => notes.MarkReadAsync(id, noteId)).ConfigureAwait(false))
        {
            await RefreshAsync().ConfigureAwait(false);
        }
    }

    public async Task DeleteAsync(Guid noteId)
    {
        if (await RunAsync(id => notes.DeleteAsync(id, noteId), "The note was deleted.").ConfigureAwait(false))
        {
            await RefreshAsync().ConfigureAwait(false);
        }
    }

    private async Task RefreshAsync()
    {
        var status = Status;
        await RunAsync(async id => Notes = await notes.ListAsync(id).ConfigureAwait(false)).ConfigureAwait(false);
        Status ??= status;
    }
}
