using Avalonia.Threading;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FollowStatus = Cantibeam.App.Services.StandbyStatus;

namespace Cantibeam.App.ViewModels;

// The standby computer: this Cantibeam follows another one (the main computer) and takes over its screen when that one
// stops answering. And the main computer's side of it: its schedule, and a revision number that says when it changed.
public sealed partial class MainWindowViewModel
{
    private StandbyFollower? _standby;
    private (bool, string?, string?, int) _standbyKey;
    private StandbyState? _standbyState;
    private string? _standbyTextKey;
    private long _scheduleRevision;

    /// <summary>What the standby computer is doing, for the status bar; empty when this computer is no standby.</summary>
    [ObservableProperty]
    public partial string StandbyStatus { get; private set; } = string.Empty;

    /// <summary>The main computer stopped answering and this computer took over its screen.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(HandBackCommand))]
    public partial bool IsStandbyTakenOver { get; private set; }

    /// <summary>Whether this computer follows a main computer.</summary>
    public bool IsStandby => _standby is not null;

    /// <summary>For tests: the follower in use.</summary>
    internal StandbyFollower? Standby => _standby;

    /// <summary>Starts, restarts or stops following the main computer to match the settings.</summary>
    public async Task ApplyStandbySettingsAsync()
    {
        var settings = _services.Settings;
        var token = settings.StandbyTokenValue;
        var key = (settings.StandbyEnabled, settings.StandbyAddress, token, settings.StandbyTakeoverSeconds);
        if (_standby is not null && key == _standbyKey)
        {
            if (settings.StandbyMirror && !IsStandbyTakenOver && _standbyState is { } state)
            {
                ShowStandbyState(state);
            }

            return;
        }

        if (_standby is { } old)
        {
            _standby = null;
            await old.StopAsync();
            old.Dispose();
        }

        _standbyKey = key;
        _standbyState = null;
        IsStandbyTakenOver = false;
        StandbyStatus = string.Empty;
        if (settings.StandbyEnabled && Uri.TryCreate(settings.StandbyAddress, UriKind.Absolute, out var address)
            && address.Scheme is "http" or "https" && !string.IsNullOrEmpty(token))
        {
            var follower = new StandbyFollower(address, token, settings.StandbyCertificate, TimeSpan.FromSeconds(Math.Clamp(settings.StandbyTakeoverSeconds, 2, 60)),
                Path.Combine(_services.Paths.Root, "standby", "main" + ScheduleFile.Extension));
            follower.CertificatePinned += fingerprint => Dispatcher.UIThread.Post(() =>
            {
                _services.Settings.StandbyCertificate = fingerprint;
                _ = SaveQuietlyAsync();
            });
            follower.StatusChanged += _ => Dispatcher.UIThread.Post(UpdateStandbyStatus);
            follower.StateReceived += state => Dispatcher.UIThread.Post(() => OnStandbyState(follower, state));
            follower.ScheduleReceived += path => Dispatcher.UIThread.Post(() => _ = LoadStandbyScheduleAsync(follower, path));
            follower.MainLost += () => Dispatcher.UIThread.Post(() => TakeOverFromMain(follower));
            follower.MainBack += () => Dispatcher.UIThread.Post(UpdateStandbyStatus);
            _standby = follower;
            follower.Start();
        }

        OnPropertyChanged(nameof(IsStandby));
        UpdateStandbyStatus();
    }

    private void OnStandbyState(StandbyFollower follower, StandbyState state)
    {
        if (!ReferenceEquals(follower, _standby))
        {
            return;
        }

        _standbyState = state;
        if (_services.Settings.StandbyMirror && !IsStandbyTakenOver)
        {
            ShowStandbyState(state);
        }

        UpdateStandbyStatus();
    }

    private async Task LoadStandbyScheduleAsync(StandbyFollower follower, string path)
    {
        if (!ReferenceEquals(follower, _standby) || IsStandbyTakenOver)
        {
            return; // After taking over, the operator works with the schedule as it was.
        }

        try
        {
            var schedule = await ScheduleFile.LoadAsync(path, _services.Paths.EmbeddedMediaDirectory);
            schedule.FilePath = null;
            schedule.IsModified = false;
            Document.Replace(schedule);
            if (_services.Settings.StandbyMirror && _standbyState is { } state)
            {
                _standbyTextKey = null;
                ShowStandbyState(state);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ReportProblem(Loc.F("The main computer's schedule could not be opened here: {0}", ex.Message));
        }
    }

    // The main computer went silent: show what it showed, on this computer's projector.
    private void TakeOverFromMain(StandbyFollower follower)
    {
        if (!ReferenceEquals(follower, _standby) || IsStandbyTakenOver)
        {
            return;
        }

        if (_standbyState is not { IsLive: true } state)
        {
            UpdateStandbyStatus(); // Nothing was on screen there: nothing to take over.
            return;
        }

        IsStandbyTakenOver = true;
        ShowStandbyState(state);
        IsProjectorOff = false;
        if (!IsProjectorOpen)
        {
            _projector?.ShowProjector();
            IsProjectorOpen = _projector?.IsProjectorOpen ?? false;
        }

        ReportProblem(Loc.T("The main computer stopped answering. This computer took over the projector."));
        UpdateStandbyStatus();
    }

    /// <summary>Gives the screen back to the main computer: this one clears its live screen and follows again.</summary>
    [RelayCommand(CanExecute = nameof(IsStandbyTakenOver))]
    private void HandBack()
    {
        IsStandbyTakenOver = false;
        if (_services.Settings.StandbyMirror && _standbyState is { } state)
        {
            ShowStandbyState(state);
        }
        else
        {
            LiveControl.Clear(remember: false);
            if (IsProjectorOpen)
            {
                _projector?.HideProjector();
                IsProjectorOpen = _projector?.IsProjectorOpen ?? false;
            }
        }

        UpdateStandbyStatus();
    }

    /// <summary>
    /// Puts what the main computer shows live here: the same item of the same schedule when this computer has it, or
    /// else the words the main computer sent, in the default theme. Black, logo and hidden text follow too.
    /// </summary>
    internal void ShowStandbyState(StandbyState state)
    {
        if (!state.IsLive)
        {
            if (Live.Item is not null)
            {
                LiveControl.Clear(remember: false);
            }

            _standbyTextKey = null;
        }
        else if (state.LiveItem >= 0 && state.LiveItem < ScheduleItems.Count && IsTitled(ScheduleItems[state.LiveItem], state.Title))
        {
            var item = ScheduleItems[state.LiveItem];
            _standbyTextKey = null;
            if (!ReferenceEquals(Live.Item, item))
            {
                var slides = item.BuildSlides(SlideOptions());
                LiveControl.Show(item, slides, ThemeFor(item), Math.Clamp(state.Index, 0, Math.Max(0, slides.Count - 1)), keepScreen: true);
            }
            else if (state.Index >= 0 && state.Index < Live.Slides.Count)
            {
                Live.SelectedIndex = state.Index;
            }
        }
        else
        {
            var text = string.Join("\n\n", state.Slides.Select(s => string.Join("\n", s.Lines)));
            var key = state.Title + "\u0001" + text;
            if (key != _standbyTextKey || Live.Item is null)
            {
                _standbyTextKey = key;
                var item = new TextItem(state.Title ?? string.Empty, text);
                var slides = item.BuildSlides(SlideOptions());
                LiveControl.Show(item, slides, ThemeFor(item), Math.Clamp(state.Index, 0, Math.Max(0, slides.Count - 1)), keepScreen: true);
            }
            else if (state.Index >= 0 && state.Index < Live.Slides.Count)
            {
                Live.SelectedIndex = state.Index;
            }
        }

        LiveControl.IsBlack = state.IsBlack;
        LiveControl.IsLogoShown = state.IsLogoShown && HasLogo();
        LiveControl.IsTextHidden = state.IsTextHidden;
        LiveControl.IsBackgroundHidden = state.IsBackgroundHidden;
        LiveControl.AreNoticesHidden = state.AreNoticesHidden;
    }

    // The title of a presentation says which slides it shows, in the language of the main computer.
    private static bool IsTitled(ScheduleItem item, string? title) =>
        item.Title == title || (item is PresentationItem presentation && title?.StartsWith(presentation.FileName, StringComparison.Ordinal) == true);

    private void UpdateStandbyStatus()
    {
        if (_standby is not { } standby)
        {
            StandbyStatus = string.Empty;
            return;
        }

        var main = Uri.TryCreate(_services.Settings.StandbyAddress, UriKind.Absolute, out var address) ? address.Host : string.Empty;
        StandbyStatus = IsStandbyTakenOver
            ? standby.Status == FollowStatus.Following
                ? Loc.F("Standby: {0} answers again. Hand back when it is ready.", main)
                : Loc.F("Standby: this computer took over the screen from {0}.", main)
            : standby.Status switch
            {
                FollowStatus.Following when _standbyState is { IsLive: true } state => Loc.F("Standby: following {0} (live: {1})", main, state.Title ?? string.Empty),
                FollowStatus.Following => Loc.F("Standby: following {0}", main),
                FollowStatus.MainQuiet => Loc.F("Standby: {0} is not answering...", main),
                FollowStatus.MainLost => Loc.F("Standby: {0} is not answering; nothing was live to take over.", main),
                FollowStatus.MainClosed => Loc.F("Standby: Cantibeam was closed on {0}.", main),
                FollowStatus.Refused => Loc.F("Standby: {0} refuses the token, or its control API is off.", main),
                FollowStatus.CertificateChanged => Loc.F("Standby: {0} shows another certificate than before. Turn the standby off and on again in Options to trust it.", main),
                _ => Loc.F("Standby: connecting to {0}...", main),
            };
    }

    // ---- The main computer's side ----

    /// <summary>Writes the schedule as a schedule file, media included, for a standby computer (called off the UI thread).</summary>
    private async Task WriteScheduleForStandbyAsync(Stream output, CancellationToken cancellationToken)
    {
        var schedule = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var copy = new Schedule();
            foreach (var item in ScheduleItems)
            {
                copy.Items.Add(item);
            }

            return copy;
        });

        // Written to a file first: a zip is not written to a network stream in one go.
        var temp = Path.Combine(Path.GetTempPath(), "cantibeam-standby-" + Guid.NewGuid().ToString("N") + ScheduleFile.Extension);
        await using var file = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await ScheduleFile.WritePackageAsync(schedule, file, (path, _) => Task.FromResult<Stream?>(File.Exists(path) ? File.OpenRead(path) : null), cancellationToken);
        file.Position = 0;
        await file.CopyToAsync(output, cancellationToken);
    }
}
