using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class ProblemListTests
{
    [Fact]
    public void Problems_are_kept_newest_first_without_repeats()
    {
        var list = new ProblemList();
        Assert.False(list.HasProblems);
        Assert.False(list.ClearCommand.CanExecute(null));

        var item = new TextItem("Welcome", "a");
        list.Report("first");
        list.Report("second", item);
        list.Report("second", item); // The same again: kept once.
        list.Report("  ");
        Assert.Equal(2, list.Count);
        Assert.Equal("second", list.Entries[0].Message);
        Assert.Equal("Welcome", list.Entries[0].ItemTitle);
        Assert.Null(list.Entries[1].ItemTitle);
        Assert.NotEmpty(list.Entries[0].TimeText);

        for (var i = 0; i < ProblemList.MaxEntries + 5; i++)
        {
            list.Report($"problem {i}");
        }

        Assert.Equal(ProblemList.MaxEntries, list.Count);
        Assert.Equal($"problem {ProblemList.MaxEntries + 4}", list.Entries[0].Message);

        Assert.True(list.ClearCommand.CanExecute(null));
        list.ClearCommand.Execute(null);
        Assert.False(list.HasProblems);
    }
}
