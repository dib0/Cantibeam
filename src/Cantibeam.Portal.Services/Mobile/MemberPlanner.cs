using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Services.Assistants;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Storage;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Portal.Services.Mobile;

/// <summary>
/// What the mobile app does for the member who linked it, always with that member's rights: the same services the
/// portal's pages use, answered in the messages of the member API. Unlike an AI assistant the member may remove
/// items and notes here, as on the portal's pages.
/// </summary>
public sealed class MemberPlanner(
    MemberService members, ScheduleService schedules, RoleService roles, NoteService notes, SharingService sharing,
    SongLibraryService songs, LibraryService library, AssistantPlanner items, OrganisationService organisations, TimeProvider clock,
    AvailabilityService availability, SongNoteService songNotes, ProposalService proposals)
{
    /// <summary>How many coming schedules, tasks and unread notes the overview shows.</summary>
    public const int OverviewRows = 5;

    /// <summary>Who the member is, with the language the portal uses for them.</summary>
    public async Task<MemberProfileDto> ProfileAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var profile = await members.GetProfileAsync(userId, cancellationToken).ConfigureAwait(false);
        return new MemberProfileDto(profile.Id, profile.DisplayName, profile.OrganisationName, profile.IsOwner, profile.EffectiveLanguage,
            await organisations.LogoVersionAsync(userId, cancellationToken).ConfigureAwait(false),
            await songs.HasAiAsync(userId, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The app's first page: the coming services, the member's tasks and unread notes.</summary>
    public async Task<MemberOverviewDto> OverviewAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var profile = await ProfileAsync(userId, cancellationToken).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var coming = await schedules.ListAsync(userId, today, null, cancellationToken).ConfigureAwait(false);
        var tasks = await roles.MyTasksAsync(userId, OverviewRows, cancellationToken).ConfigureAwait(false);
        var unread = (await notes.ListAsync(userId, null, cancellationToken).ConfigureAwait(false)).Where(n => n.ToMe && !n.IsRead).Take(OverviewRows);
        return new MemberOverviewDto(profile, today, [.. coming.Take(OverviewRows).Select(Schedule)],
            [.. tasks.Select(t => new MemberTaskDto(t.ScheduleId, t.Date, t.Title, t.Role, t.RoleId, Answer(t.Answer), t.Modified, t.ChangedByMe))], [.. unread.Select(Note)]);
    }

    /// <summary>The schedules from <paramref name="from"/> on (all when null), by date.</summary>
    public async Task<List<MemberScheduleDto>> SchedulesAsync(Guid userId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default) =>
        [.. (await schedules.ListAsync(userId, from, to, cancellationToken).ConfigureAwait(false)).Select(Schedule)];

    /// <summary>A schedule with its items, tasks and notes.</summary>
    public async Task<MemberScheduleDetailDto> ScheduleAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        var detail = await schedules.GetAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
        // Only a schedule with presentations needs the library's standard presentations, to tell which are the same.
        var standards = detail.Items.Any(i => i is PresentationItem)
            ? (await library.ListPresentationsAsync(userId, cancellationToken).ConfigureAwait(false)).ToDictionary(f => f.Name, f => f.Sha256, StringComparer.Ordinal)
            : [];
        var tasks = await roles.ListAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
        var comments = await notes.ListCommentsAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
        var link = await sharing.ShareLinkAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
        var proposed = await proposals.ListAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
        var away = await availability.AwayOnAsync(userId, detail.Date, cancellationToken).ConfigureAwait(false);
        var myNotes = await songNotes.GetAsync(userId,
            [.. detail.Items.OfType<SongItem>().Select(s => s.Song.SyncId).Where(id => id != Guid.Empty)], cancellationToken).ConfigureAwait(false);
        return new MemberScheduleDetailDto(
            detail.Id, detail.Date, detail.Title, detail.Status, detail.LockedByMe ? null : detail.LockedBy, detail.Modified, detail.ModifiedBy,
            [.. detail.Items.Select((item, i) => Item(item, i + 1) with
            {
                CanBeStandard = CanBeStandard(item, detail, standards),
                MyNote = item is SongItem song && myNotes.TryGetValue(song.Song.SyncId, out var note) ? note : null,
            })],
            [.. tasks.Select(r => new MemberRoleDto(r.Id, r.Role, r.UserId, r.PersonName, r.Mine, Answer(r.Answer), r.Away))],
            [.. comments.Select(c => new MemberCommentDto(c.Id, c.AuthorName, c.Text, c.CreatedAt, c.Mine))],
            link,
            [.. proposed.Select(p => new MemberProposalDto(p.Id, p.SongId, p.Title, p.Author, p.Reference, p.ProposedBy, p.Note, p.Mine))],
            [.. away]);
    }

    private static string Answer(Data.Entities.RoleAnswer answer) => answer switch
    {
        Data.Entities.RoleAnswer.Accepted => MemberApi.Accepted,
        Data.Entities.RoleAnswer.Declined => MemberApi.Declined,
        _ => string.Empty,
    };

    /// <summary>The member says yes or no to a task of theirs (null: nothing yet). Answers the schedule it is in.</summary>
    public async Task AnswerRoleAsync(Guid userId, Guid roleId, bool? accepted, CancellationToken cancellationToken = default) =>
        await roles.AnswerAsync(userId, roleId, accepted, cancellationToken).ConfigureAwait(false);

    /// <summary>The member's days away that are not over yet.</summary>
    public async Task<List<MemberAwayDto>> AwayAsync(Guid userId, CancellationToken cancellationToken = default) =>
        [.. (await availability.MineAsync(userId, cancellationToken).ConfigureAwait(false)).Select(a => new MemberAwayDto(a.Id, a.From, a.To, a.Reason))];

    /// <summary>Notes days on which the member is away; answers all of them.</summary>
    public async Task<List<MemberAwayDto>> AddAwayAsync(Guid userId, NewAwayRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await availability.AddAsync(userId, request.From, request.To, request.Reason, cancellationToken).ConfigureAwait(false);
        return await AwayAsync(userId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes days away of the member.</summary>
    public Task RemoveAwayAsync(Guid userId, Guid id, CancellationToken cancellationToken = default) => availability.RemoveAsync(userId, id, cancellationToken);

    /// <summary>Proposes a song of the library for a service.</summary>
    public async Task<MemberScheduleDetailDto> ProposeAsync(Guid userId, Guid scheduleId, NewProposalRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await proposals.ProposeAsync(userId, scheduleId, request.SongId, request.Note, cancellationToken).ConfigureAwait(false);
        return await ScheduleAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Adds a proposed song to the end of its schedule; the proposal then goes.</summary>
    public async Task<MemberScheduleDetailDto> AcceptProposalAsync(Guid userId, Guid proposalId, CancellationToken cancellationToken = default)
    {
        var (scheduleId, songId) = await proposals.FindAsync(userId, proposalId, cancellationToken).ConfigureAwait(false);
        await AddItemAsync(userId, scheduleId, new NewItemRequest("song", SongId: songId), cancellationToken).ConfigureAwait(false);
        await proposals.RemoveAsync(userId, proposalId, cancellationToken).ConfigureAwait(false);
        return await ScheduleAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sets a proposal aside.</summary>
    public Task RemoveProposalAsync(Guid userId, Guid proposalId, CancellationToken cancellationToken = default) => proposals.RemoveAsync(userId, proposalId, cancellationToken);

    /// <summary>Keeps the member's own note with a song; an empty text removes it. Answers the song.</summary>
    public async Task<MemberSongDetailDto> SaveSongNoteAsync(Guid userId, Guid songId, string? text, CancellationToken cancellationToken = default)
    {
        await songNotes.SaveAsync(userId, songId, text, cancellationToken).ConfigureAwait(false);
        return await SongAsync(userId, songId, cancellationToken).ConfigureAwait(false);
    }

    // A presentation with a file of the schedule, when the library has no standard presentation of that name (as a
    // PowerPoint or a PDF file). The app has one button and asks nothing, so it never puts a file in the place of
    // another: an old schedule's copy would silently take the place of this year's version. That is for the portal,
    // where the button says what it replaces.
    private static bool CanBeStandard(ScheduleItem item, ScheduleDetail detail, Dictionary<string, string> standards) =>
        item is PresentationItem presentation && OrganisationFiles.FileIdOf(presentation.Path) is { } id
        && detail.Files.Any(f => f.Id == id)
        && !standards.Keys.Any(name => SameStandard(name, presentation.FileName));

    private static bool SameStandard(string libraryName, string fileName) =>
        string.Equals(Path.GetFileNameWithoutExtension(libraryName), Path.GetFileNameWithoutExtension(fileName), StringComparison.OrdinalIgnoreCase);

    /// <summary>What a new schedule can start from, the Bibles for passages, the standard presentations and the members for tasks and notes.</summary>
    public async Task<MemberChoicesDto> ChoicesAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var templates = await schedules.ListTemplatesAsync(userId, cancellationToken).ConfigureAwait(false);
        var bibles = await library.ListFilesAsync(userId, LibraryFileKind.Bible, cancellationToken).ConfigureAwait(false);
        var people = await roles.PeopleAsync(userId, cancellationToken).ConfigureAwait(false);
        var presentations = await library.ListPresentationsAsync(userId, cancellationToken).ConfigureAwait(false);
        return new MemberChoicesDto(
            [.. templates.Select(t => new MemberTemplateDto(t.Id, t.Name, t.ItemCount))],
            [.. bibles.Select(b => b.Name).Order(StringComparer.OrdinalIgnoreCase)],
            [.. people.Select(p => new MemberPersonDto(p.Id, p.Name))],
            [.. presentations.Select(p => p.Name.Split('/')[^1]).Order(StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>Creates a schedule as a draft: empty, or from a template. Returns it.</summary>
    public async Task<MemberScheduleDetailDto> CreateScheduleAsync(Guid userId, NewScheduleRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var id = request.TemplateId is { } template
            ? await schedules.CreateFromTemplateAsync(userId, template, request.Date, request.Title, cancellationToken).ConfigureAwait(false)
            : await schedules.CreateAsync(userId, request.Date, request.Title, ScheduleStatus.Draft, cancellationToken).ConfigureAwait(false);
        return await ScheduleAsync(userId, id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Changes the date, title or status of a schedule; what is null stays.</summary>
    public async Task<MemberScheduleDetailDto> ChangeScheduleAsync(Guid userId, Guid scheduleId, ScheduleChangeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Date is null && string.IsNullOrWhiteSpace(request.Title))
        {
            // The status alone needs no edit lock, as on the portal's pages.
            if (request.Status is { } status)
            {
                await schedules.SetStatusAsync(userId, scheduleId, status, cancellationToken).ConfigureAwait(false);
            }

            return await ScheduleAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
        }

        // A change that also makes the schedule a draft again is the step back itself, so it may change a ready one.
        return await EditAsync(userId, scheduleId, (detail, _) =>
        {
            detail.Date = request.Date ?? detail.Date;
            detail.Title = string.IsNullOrWhiteSpace(request.Title) ? detail.Title : request.Title.Trim();
            detail.Status = request.Status ?? detail.Status;
            return Task.CompletedTask;
        }, reopens: request.Status == ScheduleStatus.Draft, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Adds an item to a schedule, at its position or at the end.</summary>
    public async Task<MemberScheduleDetailDto> AddItemAsync(Guid userId, Guid scheduleId, NewItemRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.Equals(request.Type, MemberApi.PresentationItem, StringComparison.OrdinalIgnoreCase))
        {
            // A copy of a standard presentation: made once the schedule is taken for editing, as a file of the schedule.
            var name = LibraryPath.PresentationsFolder + "/" + (request.Title ?? string.Empty).Trim();
            return await EditAsync(userId, scheduleId, async (_, current) =>
            {
                var copy = await schedules.AddStandardPresentationAsync(userId, scheduleId, name, cancellationToken).ConfigureAwait(false);
                current.Insert(request.Position is { } position ? Math.Clamp(position - 1, 0, current.Count) : current.Count, copy);
            }, cancellationToken).ConfigureAwait(false);
        }

        var spec = new AssistantItemSpec
        {
            Type = request.Type ?? string.Empty, SongId = request.SongId, Verses = request.Verses, Reference = request.Reference,
            Bible = request.Bible, Title = request.Title, Text = request.Text, Minutes = request.Minutes,
        };
        ScheduleItem built;
        try
        {
            built = await items.BuildItemAsync(userId, spec, cancellationToken).ConfigureAwait(false);
        }
        catch (AssistantException ex)
        {
            // The check's own words, as an AI assistant gets them; they name what is wrong with the item.
            throw new PortalException(PortalErrorKind.Invalid, "{0}", ex.Message);
        }

        return await EditAsync(userId, scheduleId, (_, current) =>
        {
            var at = request.Position is { } position ? Math.Clamp(position - 1, 0, current.Count) : current.Count;
            current.Insert(at, built);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Stores a file the member shared from the phone (a picture, video, music file, PDF or presentation) and adds it
    /// to the end of a schedule.
    /// </summary>
    public async Task<MemberScheduleDetailDto> AddFileAsync(
        Guid userId, Guid scheduleId, Stream content, string? fileName, string? contentType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        // Only the file's own name: never a folder from the phone.
        var name = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/')).Trim();
        if (ScheduleItemTypes.ForFile(name) is null)
        {
            // Said before the schedule is taken for editing, and before anything of the file is kept.
            throw PortalException.Invalid("Cantibeam cannot show this kind of file. Add pictures, videos, music, PDF or PowerPoint files.");
        }

        return await EditAsync(userId, scheduleId, async (_, current) =>
            current.Add(await schedules.AddFileAsync(userId, scheduleId, content, name, contentType, cancellationToken).ConfigureAwait(false)),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Makes the presentation at <paramref name="position"/> (from 1) a standard presentation of the library, in the
    /// place of one of the same name. <paramref name="title"/> is the title the app showed there: when the schedule
    /// changed meanwhile and another item is at that position, nothing happens. The schedule itself does not change,
    /// so this needs no edit lock.
    /// </summary>
    public async Task<MemberScheduleDetailDto> MakeStandardAsync(Guid userId, Guid scheduleId, int position, string? title, CancellationToken cancellationToken = default)
    {
        var detail = await schedules.GetAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
        RequirePosition(position, detail.Items.Count);
        var item = detail.Items[position - 1];
        if (title is not null && !string.Equals(item.Title, title, StringComparison.Ordinal))
        {
            throw PortalException.Conflict("Someone else changed this schedule in the meantime. Open it again to see their changes.");
        }

        if (item is not PresentationItem presentation || OrganisationFiles.FileIdOf(presentation.Path) is not { } file)
        {
            throw PortalException.Invalid("Only a PowerPoint or PDF presentation can be a standard presentation.");
        }

        // The app only offers this when the library has no standard presentation of this name; when one came
        // meanwhile, it stays as it is and the app sees that in the answer.
        if (!(await library.ListPresentationsAsync(userId, cancellationToken).ConfigureAwait(false)).Any(s => SameStandard(s.Name, presentation.FileName)))
        {
            await library.SaveAsStandardAsync(userId, scheduleId, file, cancellationToken).ConfigureAwait(false);
        }

        return await ScheduleAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Moves the item at position <paramref name="from"/> to position <paramref name="to"/> (both from 1).</summary>
    public Task<MemberScheduleDetailDto> MoveItemAsync(Guid userId, Guid scheduleId, int from, int to, CancellationToken cancellationToken = default) =>
        EditAsync(userId, scheduleId, (_, current) =>
        {
            RequirePosition(from, current.Count);
            RequirePosition(to, current.Count);
            var item = current[from - 1];
            current.RemoveAt(from - 1);
            current.Insert(to - 1, item);
        }, cancellationToken);

    /// <summary>
    /// Removes the item at <paramref name="position"/> (from 1). <paramref name="title"/> is the title the app showed
    /// there: when the schedule changed meanwhile and another item is at that position, nothing is removed.
    /// </summary>
    public Task<MemberScheduleDetailDto> RemoveItemAsync(Guid userId, Guid scheduleId, int position, string? title, CancellationToken cancellationToken = default) =>
        EditAsync(userId, scheduleId, (_, current) =>
        {
            RequirePosition(position, current.Count);
            if (title is not null && !string.Equals(current[position - 1].Title, title, StringComparison.Ordinal))
            {
                throw PortalException.Conflict("Someone else changed this schedule in the meantime. Open it again to see their changes.");
            }

            current.RemoveAt(position - 1);
        }, cancellationToken);

    /// <summary>Gives a task in a service to a member, or to someone without an account.</summary>
    public async Task<MemberScheduleDetailDto> AddRoleAsync(Guid userId, Guid scheduleId, NewRoleRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await roles.AddAsync(userId, scheduleId, request.Role, request.MemberId, request.PersonName, cancellationToken).ConfigureAwait(false);
        return await ScheduleAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes a task from a service.</summary>
    public Task RemoveRoleAsync(Guid userId, Guid roleId, CancellationToken cancellationToken = default) =>
        roles.RemoveAsync(userId, roleId, cancellationToken);

    /// <summary>
    /// Shares a schedule: the read-only page for people without an account. A schedule that is shared already keeps
    /// its link, so the link someone was sent before keeps working.
    /// </summary>
    public async Task<MemberScheduleDetailDto> ShareAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        if (await sharing.ShareLinkAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false) is null)
        {
            await sharing.ShareAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
        }

        return await ScheduleAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops sharing a schedule: its link stops working at once.</summary>
    public Task StopSharingAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default) =>
        sharing.StopSharingAsync(userId, scheduleId, cancellationToken);

    /// <summary>Writes a note on a schedule; <paramref name="link"/> opens the schedule on the portal, for the e-mail.</summary>
    public async Task<MemberScheduleDetailDto> CommentAsync(Guid userId, Guid scheduleId, string text, Uri? link, CancellationToken cancellationToken = default)
    {
        await notes.CommentAsync(userId, scheduleId, text, link, cancellationToken).ConfigureAwait(false);
        return await ScheduleAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes a note on a schedule: its writer may, and owners may.</summary>
    public Task DeleteCommentAsync(Guid userId, Guid commentId, CancellationToken cancellationToken = default) =>
        notes.DeleteCommentAsync(userId, commentId, cancellationToken);

    /// <summary>The notes the member wrote or received, newest first.</summary>
    public async Task<List<MemberNoteDto>> NotesAsync(Guid userId, CancellationToken cancellationToken = default) =>
        [.. (await notes.ListAsync(userId, null, cancellationToken).ConfigureAwait(false)).Select(Note)];

    /// <summary>Sends a note to a member (or to the member themselves); <paramref name="link"/> is for the e-mail.</summary>
    public async Task SendNoteAsync(Guid userId, NewNoteRequest request, Uri? link, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await notes.SendAsync(userId, request.RecipientId, request.Text, request.ScheduleId, link, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Marks a note to the member as read.</summary>
    public Task MarkNoteReadAsync(Guid userId, Guid noteId, CancellationToken cancellationToken = default) =>
        notes.MarkReadAsync(userId, noteId, cancellationToken);

    /// <summary>Deletes a note of the member.</summary>
    public Task DeleteNoteAsync(Guid userId, Guid noteId, CancellationToken cancellationToken = default) =>
        notes.DeleteAsync(userId, noteId, cancellationToken);

    /// <summary>Songs found by book and number, title, author, CCLI number or words of the lyrics, with when each was last used.</summary>
    public async Task<List<MemberSongDto>> SongsAsync(Guid userId, string? query, CancellationToken cancellationToken = default)
    {
        var found = (await songs.SearchAsync(userId, query, cancellationToken).ConfigureAwait(false)).Take(MemberApi.MaxSongs).ToList();
        var used = await songs.LastUsedAsync(userId, [.. found.Select(s => s.Id)], cancellationToken).ConfigureAwait(false);
        return [.. found.Select(s => new MemberSongDto(s.Id, s.Title, s.Author, s.Ccli, s.Reference, used.TryGetValue(s.Id, out var at) ? at : null))];
    }

    /// <summary>The songs of the library that fit a theme, chosen by the organisation's AI service, with reasons in the member's language.</summary>
    public async Task<List<MemberSuggestionDto>> SuggestSongsAsync(Guid userId, SongSuggestionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var profile = await members.GetProfileAsync(userId, cancellationToken).ConfigureAwait(false);
        var found = await songs.SuggestAsync(userId, request.Theme, request.Extra, profile.EffectiveLanguage, cancellationToken).ConfigureAwait(false);
        return [.. found.Select(s => new MemberSuggestionDto(s.Song.Id, s.Song.Title, s.Song.Author, s.Song.Reference, s.Reason))];
    }

    /// <summary>A song with its lyrics, in the order its sections are sung.</summary>
    public async Task<MemberSongDetailDto> SongAsync(Guid userId, Guid songId, CancellationToken cancellationToken = default)
    {
        var song = await songs.GetAsync(userId, songId, cancellationToken).ConfigureAwait(false);
        var used = await songs.LastUsedAsync(userId, [songId], cancellationToken).ConfigureAwait(false);
        return new MemberSongDetailDto(
            songId, song.Title, song.Author, song.Ccli, song.Copyright, song.Reference, song.Key, song.Capo, song.Notes,
            [.. song.GetSectionsInSequence().Select(Section)], [.. song.Translations.Keys.Order(StringComparer.CurrentCultureIgnoreCase)],
            used.TryGetValue(songId, out var at) ? at : null, Addresses(song),
            await songNotes.GetAsync(userId, songId, cancellationToken).ConfigureAwait(false) is { Length: > 0 } note ? note : null, CanNote: true);
    }

    /// <summary>
    /// How often each song was used from <paramref name="from"/> to <paramref name="to"/> (both days included, in
    /// UTC); without dates the last twelve months, as on the Song statistics page.
    /// </summary>
    public async Task<MemberUsageDto> UsageAsync(Guid userId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default)
    {
        var last = to ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var first = from ?? last.AddYears(-1).AddDays(1);
        if (last < first || last == DateOnly.MaxValue)
        {
            throw PortalException.Invalid("The last day must not be before the first day.");
        }

        var summary = await library.UsageAsync(userId,
            new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            new DateTimeOffset(last.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), cancellationToken).ConfigureAwait(false);
        return new MemberUsageDto(first, last, summary.Sum(s => s.Times),
            [.. summary.Select(s => new MemberSongUsageDto(s.Title, s.Author, s.Ccli, s.Times, s.LastUsed))]);
    }

    /// <summary>The fields of a schedule an edit may change.</summary>
    private sealed class EditableDetail(DateOnly date, string title, ScheduleStatus status)
    {
        public DateOnly Date { get; set; } = date;

        public string Title { get; set; } = title;

        public ScheduleStatus Status { get; set; } = status;
    }

    // Takes the edit lock, applies the change and saves, then gives the lock back: one short edit, so the app never
    // holds a schedule while the phone is in a pocket. Refused while someone edits the schedule on the portal, the
    // member included, whose open editor would otherwise lose the change. Refused too for a schedule that is ready:
    // that is what the church computers show, so it goes back to draft first, which is a step the member takes knowingly.
    private Task<MemberScheduleDetailDto> EditAsync(
        Guid userId, Guid scheduleId, Action<EditableDetail, List<ScheduleItem>> change, CancellationToken cancellationToken) =>
        EditAsync(userId, scheduleId, (detail, current) =>
        {
            change(detail, current);
            return Task.CompletedTask;
        }, cancellationToken);

    private Task<MemberScheduleDetailDto> EditAsync(
        Guid userId, Guid scheduleId, Func<EditableDetail, List<ScheduleItem>, Task> change, CancellationToken cancellationToken) =>
        EditAsync(userId, scheduleId, change, reopens: false, cancellationToken);

    private async Task<MemberScheduleDetailDto> EditAsync(
        Guid userId, Guid scheduleId, Func<EditableDetail, List<ScheduleItem>, Task> change, bool reopens, CancellationToken cancellationToken)
    {
        var before = await schedules.GetAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
        if (before.LockedByMe)
        {
            throw PortalException.Conflict("You are editing this schedule on the portal. Choose Done or Undo my changes there first.");
        }

        RequireDraft(before, reopens);

        var locked = await schedules.AcquireLockAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
        if (!locked.Acquired)
        {
            throw PortalException.Conflict("{0} is editing this schedule. Try again later.", locked.HolderName ?? string.Empty);
        }

        try
        {
            var detail = await schedules.GetAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
            // Once more now that nobody else can change it: someone may have marked it ready a moment ago.
            RequireDraft(detail, reopens);
            var current = detail.Items.ToList();
            var editable = new EditableDetail(detail.Date, detail.Title, detail.Status);
            await change(editable, current).ConfigureAwait(false);
            await schedules.SaveAsync(userId, scheduleId, locked.Version, editable.Date, editable.Title, editable.Status, current, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await schedules.ReleaseLockAsync(userId, scheduleId, CancellationToken.None).ConfigureAwait(false);
        }

        return await ScheduleAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
    }

    private static void RequireDraft(ScheduleDetail schedule, bool reopens)
    {
        if (schedule.Status == ScheduleStatus.Final && !reopens)
        {
            throw PortalException.Conflict("This schedule is ready. Put it back to draft first to change it.");
        }
    }

    private static void RequirePosition(int position, int count)
    {
        if (position < 1 || position > count)
        {
            throw PortalException.Conflict("Someone else changed this schedule in the meantime. Open it again to see their changes.");
        }
    }

    private static MemberScheduleDto Schedule(ScheduleListItem s) => new(s.Id, s.Date, s.Title, s.Status, s.ItemCount, s.LockedBy);

    private static MemberNoteDto Note(NoteView n) =>
        new(n.Id, n.AuthorName, n.RecipientName, n.ScheduleId, n.ScheduleTitle, n.Text, n.CreatedAt, n.IsRead, n.SentByMe, n.ToMe);

    private static MemberSectionDto Section(SongSection section) =>
        new(section.Title, [.. section.Lines.Select(InlineFormat.Strip)], [.. section.Lines.Select((_, i) => section.LineChords.ElementAtOrDefault(i) ?? string.Empty)]);

    private static List<string> Addresses(Song song) => [.. SongLinks.Parse(song.Links).Select(l => l.Address.AbsoluteUri)];

    private static MemberItemDto Item(ScheduleItem item, int position) => item switch
    {
        SongItem song => new MemberItemDto(position, "song", song.Title, song.Song.Author, string.Empty, [.. song.SectionsShown().Select(Section)],
            song.Song.SyncId == Guid.Empty ? null : song.Song.SyncId, song.Song.Key, Links: Addresses(song.Song)),
        BiblePassageItem passage => new MemberItemDto(position, "bible", passage.Title, passage.BibleName,
            string.Join(' ', passage.Verses.Select(v => $"{v.Verse} {v.Text}")), []),
        TextItem text => new MemberItemDto(position, "text", text.Title, string.Empty, InlineFormat.Strip(text.Text), []),
        _ => new MemberItemDto(position, item.Kind.ToString().ToLowerInvariant(), item.Title, string.Empty, string.Empty, []),
    };
}
