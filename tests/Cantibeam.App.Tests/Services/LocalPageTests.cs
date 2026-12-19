using System.Net.Sockets;
using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

public class LocalPageTests
{
    [Fact]
    public async Task A_page_is_served_until_it_is_closed()
    {
        var page = new LocalPage("<p>é</p>");
        Assert.True(page.Address.IsLoopback);

        // A browser also opens connections it does not use.
        using var idle = new TcpClient();
        await idle.ConnectAsync("127.0.0.1", page.Address.Port, TestContext.Current.CancellationToken);
        using var client = new HttpClient();
        Assert.Equal("<p>é</p>", await client.GetStringAsync(page.Address, TestContext.Current.CancellationToken));
        Assert.Equal("<p>é</p>", await client.GetStringAsync(new Uri(page.Address, "favicon.ico"), TestContext.Current.CancellationToken));
        page.Dispose();
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetStringAsync(page.Address, TestContext.Current.CancellationToken));
    }
}
