using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Tests.ViewModels;

/// <summary>Library > Find duplicate songs.</summary>
public sealed class DuplicatesViewModelTests
{
    [Fact]
    public Task The_user_chooses_what_to_keep() => UI.Run(async () =>
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = await MainHarness.CreateAsync();
        var songs = h.Data.Services.Songs;
        var full = await h.Data.AddSongAsync("Grace", author: "Newton");
        var copy = await h.Data.AddSongAsync("Grace (copy)");
        copy.Ccli = "22025";
        copy.Notes = "softly";
        await songs.SaveAsync(copy, ct);
        await songs.SetSheetMusicAsync(copy.SyncId, "grace.pdf", ct);
        await h.Data.AddSongAsync("Other", "Verse 1\nSomething else entirely for once");
        await songs.RecordUseAsync(copy, DateTimeOffset.Now, ct);

        var vm = new DuplicatesViewModel(songs, h.Dialogs);
        await vm.LoadCommand.ExecuteAsync(null);
        var group = Assert.Single(vm.Groups);
        Assert.Equal("The same lyrics", group.Reason);
        Assert.All(group.Songs, s => Assert.True(s.IsKept)); // Nothing is chosen for the user.
        Assert.False(vm.DeleteCommand.CanExecute(null));
        Assert.Contains("Times used: 1", group.Songs.Single(s => s.Song.Id == copy.Id).Details, StringComparison.Ordinal);

        vm.KeepMostCompleteCommand.Execute(null);
        Assert.Equal([true, false], group.Songs.Select(s => s.IsKept));
        vm.KeepAllCommand.Execute(null);
        Assert.False(vm.DeleteCommand.CanExecute(null));
        foreach (var song in group.Songs)
        {
            song.IsKept = false;
        }

        Assert.Equal("Keep at least one song of every group.", vm.Status);
        Assert.False(vm.DeleteCommand.CanExecute(null));

        group.KeepOnlyCommand.Execute(group.Songs.Single(s => s.Song.Id == full.Id));
        Assert.Equal("Songs to delete: 1", vm.Status);
        h.Dialogs.ConfirmResults.Enqueue(false);
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(3, await songs.CountAsync(ct));

        h.Dialogs.ConfirmResults.Enqueue(true);
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.False(vm.HasGroups);
        Assert.Equal("Songs deleted: 1", vm.Status);
        var kept = await songs.GetAsync(full.Id, ct);
        Assert.Equal(("Newton", "22025", "softly"), (kept!.Author, kept.Ccli, kept.Notes));
        Assert.Equal("grace.pdf", await songs.SheetMusicAsync(full.SyncId, ct));
        Assert.Null(await songs.GetAsync(copy.Id, ct));

        await h.Vm.ShowDuplicatesCommand.ExecuteAsync(null);
        Assert.Equal(1, h.Dialogs.DuplicatesShown);
    });
}
