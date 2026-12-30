using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Sync.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>The shared Bibles and media (pictures, videos and standard presentations) that linked apps keep in step.</summary>
public sealed partial class LibraryViewModel(CurrentUser user, LibraryService library) : ViewModelBase(user)
{
    [ObservableProperty]
    public partial IReadOnlyList<LibraryFileDto> Bibles { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<LibraryFileDto> Media { get; set; } = [];

    /// <summary>The standard presentations: PowerPoint and PDF files a schedule takes a copy of.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<LibraryFileDto> Presentations { get; set; } = [];

    public Task LoadAsync() => RunAsync(async id =>
    {
        Bibles = await library.ListFilesAsync(id, LibraryFileKind.Bible).ConfigureAwait(false);
        var media = await library.ListFilesAsync(id, LibraryFileKind.Media).ConfigureAwait(false);
        Media = [.. media.Where(f => !LibraryPath.IsPresentation(f.Name))];
        Presentations = [.. media.Where(f => LibraryPath.IsPresentation(f.Name))];
    });

    /// <summary>A standard presentation got a new file (the page uploads it, see <c>Api/Uploads.cs</c>): say so and show it.</summary>
    public async Task ReplacedAsync()
    {
        Error = null;
        Status = PortalText.T("The standard presentation was replaced. Linked apps get the new one at their next sync.");
        await ReloadAsync().ConfigureAwait(false);
    }

    /// <summary>A file arrived in the library (the page uploads it, see <c>Api/Uploads.cs</c>): say so and show it.</summary>
    public async Task UploadedAsync()
    {
        Error = null;
        Status = PortalText.T("The file was added. Linked apps get it at their next sync.");
        await ReloadAsync().ConfigureAwait(false);
    }

    public async Task DeleteAsync(LibraryFileKind kind, string name)
    {
        if (await RunAsync(id => library.DeleteAsync(id, kind, name), "The file was deleted. Linked apps remove it at their next sync.").ConfigureAwait(false))
        {
            await ReloadAsync().ConfigureAwait(false);
        }
    }

    // Keeps the message of the action that caused the reload.
    private async Task ReloadAsync()
    {
        var status = Status;
        await LoadAsync().ConfigureAwait(false);
        Status ??= status;
    }
}
