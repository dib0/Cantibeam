using Cantibeam.Core.Schedules.Booklets;
using Cantibeam.Portal.Services.Planning;

namespace Cantibeam.Portal.Api;

/// <summary>A schedule as a file for musicians to print or pass on: PDF or Word, with or without chords.</summary>
internal static class Booklets
{
    private const string Pdf = "pdf";
    private const string Word = "docx";

    public static bool IsFormat(string? format) => format is Pdf or Word;

    /// <summary>The booklet as a download. Texts are in the language of the request at this moment.</summary>
    public static IResult File(SharedSchedule schedule, string format, bool chords)
    {
        var booklet = Booklet.Of(schedule.Title, schedule.Date, schedule.OrganisationName, schedule.Items, chords);
        var content = new MemoryStream();
        if (format == Pdf)
        {
            BookletPdf.Write(content, booklet);
        }
        else
        {
            BookletWord.Write(content, booklet);
        }

        content.Position = 0;
        return Results.File(content, format == Pdf ? "application/pdf" : "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            Booklet.FileName(schedule.Title, schedule.Date) + "." + format);
    }
}
