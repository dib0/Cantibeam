namespace Cantibeam.App.Tests;

public sealed class SmokeTests
{
    [Fact]
    public Task App_loads() => UI.Run(() =>
    {
        Assert.IsType<App>(Avalonia.Application.Current);
        Assert.True(Avalonia.Threading.Dispatcher.UIThread.CheckAccess());
    });
}
