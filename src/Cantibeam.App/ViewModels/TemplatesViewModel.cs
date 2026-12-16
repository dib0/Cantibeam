using System.Collections.ObjectModel;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>A template in the list; the standard liturgy is built in and cannot be deleted.</summary>
public sealed record TemplateEntry(string Name, bool BuiltIn)
{
    public override string ToString() => BuiltIn ? Loc.T("Standard liturgy") : Name;
}

/// <summary>
/// File > New schedule from template: start from the standard liturgy or a saved template, save the schedule on
/// screen as a template, or delete one.
/// </summary>
public sealed partial class TemplatesViewModel : ViewModelBase
{
    private readonly string _folder;
    private readonly string _mediaDirectory;
    private readonly Schedule _current;

    public TemplatesViewModel(string folder, string mediaDirectory, Schedule current)
    {
        ArgumentNullException.ThrowIfNull(current);
        _folder = folder;
        _mediaDirectory = mediaDirectory;
        _current = current;
        Refresh(null);
    }

    public ObservableCollection<TemplateEntry> Templates { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUse))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    public partial TemplateEntry? SelectedTemplate { get; set; }

    /// <summary>The name to save the schedule on screen under.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCurrentCommand))]
    public partial string NewName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Status { get; private set; } = string.Empty;

    public bool CanUse => SelectedTemplate is not null;

    /// <summary>Whether there is a schedule on screen to save as a template.</summary>
    public bool HasCurrent => _current.Items.Count > 0;

    private bool CanSaveCurrent() => HasCurrent && ScheduleTemplates.CleanName(NewName) is not null;

    [RelayCommand(CanExecute = nameof(CanSaveCurrent))]
    private async Task SaveCurrentAsync()
    {
        try
        {
            var name = await ScheduleTemplates.SaveAsync(_current, NewName, _folder);
            Refresh(name);
            NewName = string.Empty;
            Status = Loc.F("Saved the template “{0}”.", name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = Loc.F("The template could not be saved: {0}", ex.Message);
        }
    }

    private bool CanDelete() => SelectedTemplate is { BuiltIn: false };

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete()
    {
        if (SelectedTemplate is not { BuiltIn: false } template)
        {
            return;
        }

        try
        {
            ScheduleTemplates.Delete(template.Name, _folder);
            Refresh(null);
            Status = Loc.F("Deleted the template “{0}”.", template.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = Loc.F("The template could not be deleted: {0}", ex.Message);
        }
    }

    /// <summary>A new, unsaved schedule from the chosen template; null when none is chosen.</summary>
    public async Task<Schedule?> OpenSelectedAsync() => SelectedTemplate switch
    {
        null => null,
        { BuiltIn: true } => ScheduleTemplates.StandardLiturgy(Loc.T),
        var template => await ScheduleTemplates.OpenAsync(template.Name, _folder, _mediaDirectory),
    };

    private void Refresh(string? select)
    {
        Templates.Clear();
        Templates.Add(new TemplateEntry(string.Empty, BuiltIn: true));
        foreach (var name in ScheduleTemplates.List(_folder))
        {
            Templates.Add(new TemplateEntry(name, BuiltIn: false));
        }

        SelectedTemplate = Templates.FirstOrDefault(t => !t.BuiltIn && t.Name == select) ?? Templates[0];
    }
}
