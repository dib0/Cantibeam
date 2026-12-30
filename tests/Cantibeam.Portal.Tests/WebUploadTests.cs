using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Cantibeam.Core.Schedules;
using Cantibeam.Portal.Api;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>Uploads from the pages as plain HTTP requests (Api/Uploads.cs), through the whole web stack.</summary>
public sealed class WebUploadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpResponseMessage> UploadAsync(WebFixture web, string url, string? token, byte[] content, string contentType = "image/png", HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url, UriKind.Relative)) { Content = new ByteArrayContent(content) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        if (token is not null)
        {
            request.Headers.Add(Uploads.TokenHeader, token);
        }

        return await (client ?? web.Client).SendAsync(request, Ct);
    }

    private static async Task<(Guid OwnerId, Guid ScheduleId)> ScheduleAsync(WebFixture web)
    {
        await using var scope = web.Services.CreateAsyncScope();
        var owner = (await scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>().FindByEmailAsync("olivia@example.org"))!;
        var schedules = scope.ServiceProvider.GetRequiredService<ScheduleService>();
        var id = await schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 24), "Christmas Eve", cancellationToken: Ct);
        return (owner.Id, id);
    }

    [Fact]
    public async Task A_schedule_file_is_uploaded_over_http_by_the_editor()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var (ownerId, id) = await ScheduleAsync(web);
        var token = await web.TokenAsync();
        var url = Uploads.ScheduleUrl(id) + "?name=" + Uri.EscapeDataString("star of Bethlehem.png");

        // Only while editing: the lock must be the uploader's.
        using (var notEditing = await UploadAsync(web, url, token, [1, 2, 3]))
        {
            Assert.Equal(HttpStatusCode.Conflict, notEditing.StatusCode);
            Assert.False(string.IsNullOrWhiteSpace((await notEditing.Content.ReadFromJsonAsync<UploadError>(Ct))!.Error));
        }

        await using (var scope = web.Services.CreateAsyncScope())
        {
            Assert.True((await scope.ServiceProvider.GetRequiredService<ScheduleService>().AcquireLockAsync(ownerId, id, Ct)).Acquired);
        }

        using (var uploaded = await UploadAsync(web, url, token, [1, 2, 3]))
        {
            Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
            var item = (await uploaded.Content.ReadFromJsonAsync<UploadedItem>(Ct))!;
            Assert.Equal("star of Bethlehem.png", item.Name);
            Assert.StartsWith("portal-file:", item.Path, StringComparison.Ordinal);
            Assert.Equal("star of Bethlehem.png", ScheduleService.UploadedItem(item.Path, item.Name).Title);
        }

        // Refusals, with the reason in the person's language where there is one.
        using (var exe = await UploadAsync(web, Uploads.ScheduleUrl(id) + "?name=virus.exe", token, [1]))
        {
            Assert.Equal(HttpStatusCode.BadRequest, exe.StatusCode);
            Assert.Contains("cannot show this kind of file", (await exe.Content.ReadFromJsonAsync<UploadError>(Ct))!.Error, StringComparison.Ordinal);
        }

        using (var noName = await UploadAsync(web, Uploads.ScheduleUrl(id), token, [1]))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noName.StatusCode);
        }

        using (var tooLarge = await UploadAsync(web, url, token, new byte[2 * 1024 * 1024]))
        {
            Assert.Contains(tooLarge.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.RequestEntityTooLarge });
        }

        using (var unknown = await UploadAsync(web, Uploads.ScheduleUrl(Guid.NewGuid()) + "?name=a.png", token, [1]))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }
    }

    [Fact]
    public async Task A_PowerPoint_goes_along_with_the_downloaded_schedule()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var (ownerId, id) = await ScheduleAsync(web);
        var token = await web.TokenAsync();
        await using var scope = web.Services.CreateAsyncScope();
        var schedules = scope.ServiceProvider.GetRequiredService<ScheduleService>();
        Assert.True((await schedules.AcquireLockAsync(ownerId, id, Ct)).Acquired);

        // Every kind of presentation the editor offers is accepted.
        byte[] content = [80, 75, 3, 4, 42];
        var items = new List<ScheduleItem>();
        var accepted = ViewModels.ScheduleEditorViewModel.Accept(ScheduleItemKind.Presentation).Split(',');
        Assert.Contains(".pptx", accepted);
        foreach (var extension in accepted)
        {
            using var uploaded = await UploadAsync(web, Uploads.ScheduleUrl(id) + "?name=" + Uri.EscapeDataString("Sermon slides" + extension), token, content, "application/octet-stream");
            Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
            var item = (await uploaded.Content.ReadFromJsonAsync<UploadedItem>(Ct))!;
            items.Add(ScheduleService.UploadedItem(item.Path, item.Name));
        }

        var version = (await schedules.GetAsync(ownerId, id, Ct)).Version;
        await schedules.SaveAsync(ownerId, id, version, new DateOnly(2026, 12, 24), "Christmas Eve", ScheduleStatus.Final, items, Ct);

        // What the app downloads and opens.
        var folder = Directory.CreateTempSubdirectory("cantibeam-test-").FullName;
        try
        {
            var file = Path.Combine(folder, "service" + ScheduleFile.Extension);
            await using (var output = File.Create(file))
            {
                await schedules.WritePackageAsync(ownerId, id, output, Ct);
            }

            var opened = await ScheduleFile.LoadAsync(file, Path.Combine(folder, "media"), Ct);
            var presentations = opened.Items.Cast<PresentationItem>().ToList();
            Assert.Equal(accepted.Select(e => "Sermon slides" + e), presentations.Select(p => p.FileName));
            foreach (var (presentation, extension) in presentations.Zip(accepted))
            {
                Assert.Equal(extension, Path.GetExtension(presentation.Path));
                Assert.Equal(content, await File.ReadAllBytesAsync(presentation.Path, Ct));
            }
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Uploads_need_the_pages_token_and_a_signed_in_member()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var (_, id) = await ScheduleAsync(web);
        var url = Uploads.ScheduleUrl(id) + "?name=a.png";

        // Another site cannot make the browser upload: it has the cookie but not the token.
        using (var noToken = await UploadAsync(web, url, null, [1]))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        }

        using (var wrongToken = await UploadAsync(web, url, "made-up", [1]))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrongToken.StatusCode);
        }

        // Not signed in: sent to the sign-in page, nothing is stored.
        using var stranger = web.NewBrowser();
        using var anonymous = await UploadAsync(web, url, null, [1], client: stranger);
        Assert.NotEqual(HttpStatusCode.OK, anonymous.StatusCode);
        await using var scope = web.Services.CreateAsyncScope();
        var portal = scope.ServiceProvider.GetRequiredService<Services.Hosting.PortalDb>();
        await using var db = portal.Unscoped();
        Assert.False(await db.StoredFiles.IgnoreQueryFilters().AnyAsync(Ct));
    }

    [Fact]
    public async Task A_library_file_is_uploaded_over_http()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var token = await web.TokenAsync("/library");

        using (var picture = await UploadAsync(web, Uploads.LibraryUrl(LibraryFileKind.Media) + "?name=cross.png", token, [1, 2, 3]))
        {
            Assert.Equal(HttpStatusCode.OK, picture.StatusCode);
            Assert.Equal("images/cross.png", (await picture.Content.ReadFromJsonAsync<LibraryFileDto>(Ct))!.Name);
        }

        // A presentation goes to the standard presentations; a new file takes its place, under the name it had.
        using (var deck = await UploadAsync(web, Uploads.LibraryUrl(LibraryFileKind.Media) + "?name=Welcome.pptx", token, [1, 2], "application/octet-stream"))
        {
            Assert.Equal("presentations/Welcome.pptx", (await deck.Content.ReadFromJsonAsync<LibraryFileDto>(Ct))!.Name);
        }

        Assert.Equal("/upload/library/media?replace=presentations%2FWelcome.pptx", Uploads.ReplacePresentationUrl("presentations/Welcome.pptx"));
        using (var newer = await UploadAsync(web, Uploads.ReplacePresentationUrl("presentations/Welcome.pptx") + "&name=Welcome%20v2.pptx", token, [3, 4, 5], "application/octet-stream"))
        {
            Assert.Equal(HttpStatusCode.OK, newer.StatusCode);
            var entry = (await newer.Content.ReadFromJsonAsync<LibraryFileDto>(Ct))!;
            Assert.Equal(("presentations/Welcome.pptx", 3L), (entry.Name, entry.Size));
        }

        using (var missing = await UploadAsync(web, Uploads.ReplacePresentationUrl("presentations/none.pptx") + "&name=a.pptx", token, [1]))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        using (var noDeck = await UploadAsync(web, Uploads.ReplacePresentationUrl("presentations/Welcome.pptx") + "&name=cross.png", token, [1]))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noDeck.StatusCode);
            Assert.Contains("Choose a PowerPoint or PDF file.", await noDeck.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Equal("/upload/library/bible", Uploads.LibraryUrl(LibraryFileKind.Bible));
        using (var song = await UploadAsync(web, Uploads.LibraryUrl(LibraryFileKind.Media) + "?name=song.mp3", token, [1], "audio/mpeg"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, song.StatusCode);
        }

        using (var kind = await UploadAsync(web, "/upload/library/fonts?name=a.ttf", token, [1]))
        {
            Assert.Equal(HttpStatusCode.NotFound, kind.StatusCode);
        }

        // A length above the limit is refused before the body is read.
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Uploads.LibraryUrl(LibraryFileKind.Media) + "?name=big.mp4", UriKind.Relative))
        {
            Content = new ByteArrayContent(new byte[3 * 1024 * 1024]),
        };
        request.Headers.Add(Uploads.TokenHeader, token);
        using var big = await web.Client.SendAsync(request, Ct);
        Assert.Contains(big.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.RequestEntityTooLarge });
    }
}
