using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class ScheduleDocumentTests
{
    [Fact]
    public Task Changes_mark_the_document_and_its_title() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        var document = new ScheduleDocument(data.Services);
        var changes = 0;
        document.Changed += (_, _) => changes++;
        Assert.Equal("Cantibeam - Untitled schedule", document.Title);
        Assert.False(document.IsModified);

        var a = new TextItem("A", "a");
        var b = new TextItem("B", "b");
        document.Insert(99, a); // Clamped to the end.
        document.Insert(0, b);
        Assert.Equal([b, a], document.Items);
        Assert.True(document.IsModified);
        Assert.EndsWith(" *", document.Title, StringComparison.Ordinal);

        Assert.True(document.Move(a, 0));
        Assert.False(document.Move(a, 0));
        Assert.False(document.Move(a, 5));
        Assert.Equal([a, b], document.Items);
        document.Remove(b);
        document.Remove(b);
        Assert.Equal([a], document.Items);
        Assert.Equal(4, changes);
        Assert.Null(document.SavePath);
    });

    [Fact]
    public Task Saving_and_opening_replace_the_schedule() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        var document = new ScheduleDocument(data.Services);
        document.Insert(0, new TextItem("Welcome", "Good morning"));
        var path = Path.Combine(data.Root, "Sunday" + ScheduleFile.Extension);
        await document.SaveAsync(path);
        Assert.Equal(path, document.SavePath);
        Assert.False(document.IsModified);
        Assert.Equal("Cantibeam - Sunday", document.Title);

        var other = new ScheduleDocument(data.Services);
        var replaced = 0;
        other.Replaced += (_, _) => replaced++;
        var oldItems = other.Items;
        Assert.Equal("Opened Sunday" + ScheduleFile.Extension + ".", await other.OpenAsync(path));
        Assert.Equal(1, replaced);
        Assert.Equal("Welcome", Assert.Single(other.Items).Title);
        Assert.Equal(data.Root, data.Services.Settings.LastScheduleDirectory);

        // The old schedule's items are no longer watched.
        var changes = 0;
        other.Changed += (_, _) => changes++;
        oldItems.Add(new TextItem("x", "y"));
        Assert.Equal(0, changes);
    });
}
