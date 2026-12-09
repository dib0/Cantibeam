using Cantibeam.Core;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Storage;

namespace Cantibeam.Import.Songs;

/// <summary>A schedule made from a Planning Center plan, and what to tell the user about it.</summary>
public sealed record PlanScheduleResult(Schedule Schedule, IReadOnlyList<string> Report);

/// <summary>
/// Makes a schedule from the items of a plan. Songs are taken from the library, found by CCLI number or else by
/// title, so they keep the church's own lyrics and theme; a song that is not in the library uses Planning Center's
/// lyrics for this schedule only (the library is not changed). Other items become announcements with their
/// description, and plan headings are left out.
/// </summary>
public static class PlanSchedule
{
    public static async Task<PlanScheduleResult> BuildAsync(IReadOnlyList<PlanEntry> entries, SongRepository songs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(songs);
        var schedule = new Schedule();
        var report = new List<string>();
        foreach (var entry in entries)
        {
            switch (entry.Kind)
            {
                case PlanEntryKind.Header:
                    break;
                case PlanEntryKind.Song:
                    var title = entry.Song?.Title is { Length: > 0 } t ? t : entry.Title;
                    if (await songs.FindAsync(entry.Song?.Ccli, title, cancellationToken).ConfigureAwait(false) is { } library)
                    {
                        schedule.Items.Add(new SongItem(library));
                    }
                    else if (entry.Song is { Lyrics.Length: > 0 } planned)
                    {
                        schedule.Items.Add(new SongItem(planned));
                        report.Add(CoreText.F("“{0}” is not in the library; its lyrics come from Planning Center.", title));
                    }
                    else if (title.Length > 0)
                    {
                        schedule.Items.Add(new TextItem(title, title));
                        report.Add(CoreText.F("“{0}” is not in the library and Planning Center has no lyrics for it: it is a text slide with its title.", title));
                    }

                    break;
                default:
                    var text = entry.Description.Length > 0 ? entry.Description : entry.Title;
                    if (text.Length > 0)
                    {
                        schedule.Items.Add(new TextItem(entry.Title.Length > 0 ? entry.Title : CoreText.T("Announcement"), text));
                    }

                    break;
            }
        }

        if (schedule.Items.Count == 0)
        {
            report.Add(CoreText.T("The plan has no items to show."));
        }

        return new PlanScheduleResult(schedule, report);
    }
}
