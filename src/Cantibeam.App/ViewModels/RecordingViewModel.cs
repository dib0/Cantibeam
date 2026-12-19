using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using Cantibeam.App.Services;
using Cantibeam.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LibVLCSharp.Shared;

namespace Cantibeam.App.ViewModels;

/// <summary>Records the sound of the service to an MP3 file, from the toolbar.</summary>
public sealed partial class RecordingViewModel : ObservableObject, IDisposable
{
    /// <summary>When nothing was written for this long, the operator is told.</summary>
    public static readonly TimeSpan SilentAfter = TimeSpan.FromSeconds(10);

    private readonly AppSettings _settings;
    private readonly Func<Task> _save;
    private readonly IServiceRecorder _recorder;
    private readonly Func<string, Task<string?>> _pickFolder;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _started;
    private (long Size, DateTime At) _written;
    private bool _warned;
    private bool _devicesLoaded;

    public RecordingViewModel(AppSettings settings, Func<Task> save, IServiceRecorder recorder, Func<string, Task<string?>> pickFolder)
    {
        _settings = settings;
        _save = save;
        _recorder = recorder;
        _pickFolder = pickFolder;
        _recorder.Failed += () => Dispatcher.UIThread.Post(() => _ = FailAsync());
        _timer.Tick += (_, _) => Check(DateTime.Now);
        SetDevices([]);
    }

    /// <summary>Something went wrong, in words for the problem list.</summary>
    public event Action<string>? Problem;

    [ObservableProperty]
    public partial bool IsRecording { get; private set; }

    /// <summary>How long it has been recording, or the last file.</summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = string.Empty;

    /// <summary>The file being recorded, or the last one.</summary>
    public string? CurrentFile { get; private set; }

    public ObservableCollection<CameraChoice> Devices { get; } = [];

    /// <summary>The sound input that is recorded.</summary>
    [ObservableProperty]
    public partial CameraChoice? Device { get; set; }

    /// <summary>Where the recordings go.</summary>
    public string Folder => string.IsNullOrWhiteSpace(_settings.RecordingFolder)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Cantibeam")
        : _settings.RecordingFolder;

    /// <summary>Finds the sound inputs the first time the recording panel opens.</summary>
    public async Task LoadDevicesAsync(Func<IReadOnlyList<string>> find)
    {
        if (!_devicesLoaded)
        {
            _devicesLoaded = true;
            SetDevices(await Task.Run(find));
        }
    }

    private bool _settingDevices;

    private void SetDevices(IReadOnlyList<string> names)
    {
        var chosen = _settings.RecordingDevice ?? string.Empty;
        _settingDevices = true;
        Devices.Clear();
        Devices.Add(new CameraChoice(string.Empty, Loc.T("The computer's default")));
        foreach (var name in names)
        {
            Devices.Add(new CameraChoice(name, name));
        }

        if (Devices.All(d => d.Device != chosen))
        {
            Devices.Add(new CameraChoice(chosen, _devicesLoaded ? Loc.T("The chosen device (not connected now)") : chosen));
        }

        Device = Devices.First(d => d.Device == chosen);
        _settingDevices = false;
    }

    partial void OnDeviceChanged(CameraChoice? value)
    {
        if (!_settingDevices && value is not null && value.Device != (_settings.RecordingDevice ?? string.Empty))
        {
            _settings.RecordingDevice = value.Device.Length > 0 ? value.Device : null;
            _ = _save();
        }
    }

    [RelayCommand]
    private async Task ChooseFolderAsync()
    {
        if (await _pickFolder(Loc.T("Folder for recordings")) is { } folder)
        {
            _settings.RecordingFolder = folder;
            OnPropertyChanged(nameof(Folder));
            await _save();
        }
    }

    [RelayCommand]
    private async Task ToggleAsync()
    {
        if (IsRecording)
        {
            await StopAsync();
            return;
        }

        Start(DateTime.Now);
    }

    private void Start(DateTime now)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var name = now.ToString("yyyy-MM-dd HH.mm", CultureInfo.InvariantCulture);
            var file = Path.Combine(Folder, name + ".mp3");
            for (var n = 2; File.Exists(file); n++)
            {
                file = Path.Combine(Folder, $"{name} ({n}).mp3");
            }

            _recorder.Start(Device?.Device ?? string.Empty, file);
            CurrentFile = file;
        }
        catch (Exception ex) when (ex is VLCException or InvalidOperationException or IOException or UnauthorizedAccessException or DllNotFoundException)
        {
            Problem?.Invoke(Loc.F("The recording could not start: {0}", ex.Message));
            return;
        }

        (_started, _written, _warned) = (now, (0, now), false);
        IsRecording = true;
        Status = Loc.F("Recording: {0}", StageDisplay.Duration(TimeSpan.Zero));
        _timer.Start();
    }

    /// <summary>Shows the time, and warns once when nothing is being written: an unplugged input gives no error.</summary>
    public void Check(DateTime now)
    {
        if (!IsRecording)
        {
            return;
        }

        Status = Loc.F("Recording: {0}", StageDisplay.Duration(now - _started));
        var size = Size();
        if (size != _written.Size)
        {
            (_written, _warned) = ((size, now), false);
        }
        else if (!_warned && now - _written.At > SilentAfter)
        {
            _warned = true;
            Problem?.Invoke(Loc.T("The recording gets no sound. Check the sound input in the recording panel."));
        }
    }

    private long Size() => CurrentFile is { } file && new FileInfo(file) is { Exists: true } info ? info.Length : 0;

    private async Task FailAsync()
    {
        if (IsRecording)
        {
            await StopAsync();
            Problem?.Invoke(Loc.T("The recording stopped: the sound input could not be read."));
        }
    }

    public async Task StopAsync()
    {
        if (!IsRecording)
        {
            return;
        }

        IsRecording = false;
        _timer.Stop();
        await _recorder.StopAsync();
        Status = Size() > 0 ? Loc.F("Saved as {0}", Path.GetFileName(CurrentFile!)) : Loc.T("Nothing was recorded.");
    }

    public void Dispose()
    {
        _timer.Stop();
        _recorder.Dispose();
    }
}
