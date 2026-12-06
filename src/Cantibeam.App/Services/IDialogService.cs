using Cantibeam.Core.Songs;

namespace Cantibeam.App.Services;

public sealed record FileFilter(string Name, params string[] Patterns);

/// <summary>UI interactions the view models need, implemented by the views.</summary>
public interface IDialogService
{
    Task<string?> OpenFileAsync(string title, params FileFilter[] filters);

    Task<IReadOnlyList<string>> OpenFilesAsync(string title, params FileFilter[] filters);

    Task<string?> SaveFileAsync(string title, string suggestedName, params FileFilter[] filters);

    Task ShowMessageAsync(string title, string message);

    Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK");

    Task<Song?> EditSongAsync(Song song);

    Task<bool> ShowOptionsAsync();

    Task ShowQueleaImportAsync();

    Task ShowThemesAsync();
}

/// <summary>Shows and hides the projector and stage windows.</summary>
public interface IProjectorHost
{
    bool IsProjectorOpen { get; }

    void ShowProjector();

    void HideProjector();

    void ApplyScreenSettings();
}
