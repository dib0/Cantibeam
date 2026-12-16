using System.IO.Compression;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

/// <summary>Schedule templates in the app: the standard liturgy and saved templates.</summary>
public sealed class ScheduleTemplateTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-templates-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Folder => Path.Combine(_dir, "templates");

    [Fact]
    public void The_standard_liturgy_has_a_text_slide_for_each_part_in_the_given_language()
    {
        var schedule = ScheduleTemplates.StandardLiturgy(t => "nl:" + t);
        Assert.True(schedule.IsModified);
        Assert.Null(schedule.FilePath);
        Assert.Equal(ScheduleTemplates.StandardOrder.Count, schedule.Items.Count);
        var first = Assert.IsType<TextItem>(schedule.Items[0]);
        Assert.Equal("nl:Welcome and announcements", first.Title);
        Assert.Equal("nl:Blessing", schedule.Items[^1].Title);
    }

    [Fact]
    public async Task Templates_are_saved_listed_opened_and_deleted_without_touching_the_schedule()
    {
        Assert.Empty(ScheduleTemplates.List(Folder));
        var picture = Path.Combine(_dir, "church.png");
        await File.WriteAllBytesAsync(picture, [1, 2, 3], Ct);
        var schedule = new Schedule { FilePath = "service.cbschedule", IsModified = true };
        schedule.Items.Add(new TextItem("Welcome", "Hello"));
        schedule.Items.Add(new ImageItem(picture));
        schedule.Items.Add(new SongItem(new Song { Title = "Psalm 42", Lyrics = "One\n\nTwo" }) { Verses = "2" });

        Assert.Equal("Youth  service", await ScheduleTemplates.SaveAsync(schedule, " Youth: service ", Folder, Ct));
        Assert.Equal(("service.cbschedule", true), (schedule.FilePath, schedule.IsModified));
        using (var zip = ZipFile.OpenRead(Path.Combine(Folder, "Youth  service.cbschedule")))
        {
            Assert.Contains(zip.Entries, e => e.FullName.StartsWith("media/", StringComparison.Ordinal));
        }

        // The same name in other capitals replaces it.
        await ScheduleTemplates.SaveAsync(schedule, "youth  SERVICE", Folder, Ct);
        await ScheduleTemplates.SaveAsync(schedule, "Advent", Folder, Ct);
        Assert.Equal(["Advent", "youth  SERVICE"], ScheduleTemplates.List(Folder));

        var opened = await ScheduleTemplates.OpenAsync("Advent", Folder, Path.Combine(_dir, "embedded"), Ct);
        Assert.Null(opened.FilePath);
        Assert.True(opened.IsModified);
        Assert.Equal(["Welcome", "church.png", "Psalm 42: 2"], opened.Items.Select(i => i.Title));
        Assert.True(File.Exists(((ImageItem)opened.Items[1]).Path));

        ScheduleTemplates.Delete("Advent", Folder);
        ScheduleTemplates.Delete("Advent", Folder);
        ScheduleTemplates.Delete(" ", Folder);
        Assert.Equal(["youth  SERVICE"], ScheduleTemplates.List(Folder));
        await Assert.ThrowsAsync<ArgumentException>(() => ScheduleTemplates.SaveAsync(schedule, " ?* ", Folder, Ct));
    }

    [Theory]
    [InlineData("  Morning  ", "Morning")]
    [InlineData("a/b\\c", "a b c")]
    [InlineData("...", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Names_become_safe_file_names(string? name, string? expected) => Assert.Equal(expected, ScheduleTemplates.CleanName(name));

    [Fact]
    public void Long_names_are_cut() => Assert.Equal(ScheduleTemplates.MaxNameLength, ScheduleTemplates.CleanName(new string('x', 200))!.Length);
}
