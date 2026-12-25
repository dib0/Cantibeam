using System.ComponentModel;
using Avalonia.Threading;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Services.StreamDeck;

/// <summary>
/// Uses a Stream Deck plugged into this computer as Cantibeam's own control panel, without the Elgato software:
/// each key runs the action chosen in Options, and shows what it does and the state of the live screen (black,
/// logo, the live item). A Stream Deck plugged in later is found within a few seconds.
/// </summary>
public sealed class StreamDeckController : IDisposable
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(3);

    private readonly AppServices _services;
    private readonly MainWindowViewModel _vm;
    private readonly IStreamDeckFinder _finder;
    private readonly DispatcherTimer _retry;
    private IStreamDeckDevice? _device;
    private IReadOnlyList<StreamDeckKey> _keys = [];
    private StreamDeckFace[] _shown = [];
    private bool _redrawQueued;

    public StreamDeckController(AppServices services, MainWindowViewModel vm, IStreamDeckFinder finder)
    {
        _services = services;
        _vm = vm;
        _finder = finder;
        _retry = new DispatcherTimer { Interval = RetryInterval };
        _retry.Tick += (_, _) => Connect();
        vm.SettingsApplied += (_, _) => Apply();
        vm.LiveControl.PropertyChanged += OnStateChanged;
        vm.Live.PropertyChanged += OnStateChanged;
        vm.Stage.PropertyChanged += OnStateChanged;
        // Items added, moved or removed, or another schedule opened: the item keys show other titles.
        vm.Document.Changed += (_, _) => QueueRedraw();
    }

    /// <summary>Whether a Stream Deck is connected and in use.</summary>
    public bool IsConnected => _device is not null;

    /// <summary>The keys as they show now; for tests.</summary>
    public IReadOnlyList<StreamDeckFace> Faces => _shown;

    /// <summary>Connects, reconnects or lets go of the Stream Deck to match the settings.</summary>
    public void Apply()
    {
        if (!_services.Settings.StreamDeckEnabled)
        {
            _retry.Stop();
            Disconnect(clear: true);
            _vm.StreamDeckStatus = string.Empty;
            return;
        }

        if (_device is { } device)
        {
            Configure(device);
            return;
        }

        Connect();
    }

    private void Connect()
    {
        if (_device is not null || !_services.Settings.StreamDeckEnabled)
        {
            _retry.Stop();
            return;
        }

        var device = _finder.Open();
        if (device is null)
        {
            _vm.StreamDeckStatus = Loc.T("Stream Deck: not found");
            _retry.Start();
            return;
        }

        _retry.Stop();
        _device = device;
        device.KeyPressed += key => Dispatcher.UIThread.Post(() => Press(device, key));
        device.Disconnected += () => Dispatcher.UIThread.Post(() => OnDisconnected(device));
        _vm.StreamDeckStatus = Loc.F("Stream Deck: {0}", device.Model.Name);
        Configure(device);
    }

    private void Configure(IStreamDeckDevice device)
    {
        device.SetBrightness(Math.Clamp(_services.Settings.StreamDeckBrightness, 10, 100));
        _keys = StreamDeckLayout.For(_services.Settings, device.Model.Keys);
        _shown = new StreamDeckFace[device.Model.Keys];
        Redraw();
    }

    private void OnDisconnected(IStreamDeckDevice device)
    {
        if (!ReferenceEquals(device, _device))
        {
            return;
        }

        Disconnect(clear: false);
        _vm.StreamDeckStatus = Loc.T("Stream Deck: not found");
        if (_services.Settings.StreamDeckEnabled)
        {
            _retry.Start();
        }
    }

    private void Disconnect(bool clear)
    {
        if (_device is not { } device)
        {
            return;
        }

        _device = null;
        if (clear)
        {
            for (var key = 0; key < device.Model.Keys; key++)
            {
                device.SetKeyImage(key, StreamDeckFace.Blank.Render(device.Model.ImageSize));
            }
        }

        device.Dispose();
        _shown = [];
    }

    /// <summary>Runs what a key does; keys that need something that is not there do nothing.</summary>
    private void Press(IStreamDeckDevice device, int key)
    {
        if (!ReferenceEquals(device, _device) || key < 0 || key >= _keys.Count)
        {
            return;
        }

        var assigned = _keys[key];
        RemoteCommand? command = assigned.Action switch
        {
            "none" => null,
            "item" => new RemoteCommand("item", assigned.ItemIndex ?? -1),
            "section" or "message" => new RemoteCommand(assigned.Action, Text: assigned.Argument),
            _ => new RemoteCommand(assigned.Action),
        };
        if (command is not null)
        {
            _vm.RunCommand(command);
        }
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e) => QueueRedraw();

    private void QueueRedraw()
    {
        if (_device is null || _redrawQueued)
        {
            return;
        }

        // Many properties change at once when an item goes live: draw once, after them all.
        _redrawQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _redrawQueued = false;
            Redraw();
        }, DispatcherPriority.Background);
    }

    /// <summary>Sends the keys whose face changed.</summary>
    private void Redraw()
    {
        if (_device is not { } device)
        {
            return;
        }

        for (var key = 0; key < _keys.Count; key++)
        {
            var face = FaceFor(_keys[key]);
            if (!Equals(face, _shown[key]))
            {
                device.SetKeyImage(key, face.Render(device.Model.ImageSize));
                _shown[key] = face;
            }
        }
    }

    /// <summary>What a key shows now.</summary>
    public StreamDeckFace FaceFor(StreamDeckKey key)
    {
        var live = _vm.LiveControl;
        return key.Action switch
        {
            "previous" => new(StreamDeckIcon.Previous, Loc.T("Previous"), null, StreamDeckTone.Normal),
            "next" => new(StreamDeckIcon.Next, Loc.T("Next"), null, StreamDeckTone.Normal),
            "previous-item" => new(StreamDeckIcon.PreviousItem, Loc.T("Previous item"), null, StreamDeckTone.Normal),
            "next-item" => new(StreamDeckIcon.NextItem, Loc.T("Next item"), null, StreamDeckTone.Normal),
            "black" => new(StreamDeckIcon.Black, Loc.T("Black"), null, live.IsBlack ? StreamDeckTone.Black : StreamDeckTone.Normal),
            "hide" => new(StreamDeckIcon.HideText, Loc.T("Hide content"), null, live.IsTextHidden ? StreamDeckTone.Warning : StreamDeckTone.Normal),
            "background" => new(StreamDeckIcon.HideBackground, Loc.T("Background"), null, live.IsBackgroundHidden ? StreamDeckTone.Warning : StreamDeckTone.Normal),
            "notices" => new(StreamDeckIcon.HideNotices, Loc.T("Notices"), null, live.AreNoticesHidden ? StreamDeckTone.Warning : StreamDeckTone.Normal),
            "logo" => new(StreamDeckIcon.Logo, Loc.T("Logo"), null, live.IsLogoShown ? StreamDeckTone.Logo : _vm.CanShowLogo ? StreamDeckTone.Normal : StreamDeckTone.Dim),
            "clear" => new(StreamDeckIcon.Clear, Loc.T("Clear"), null, _vm.Live.Item is null ? StreamDeckTone.Dim : StreamDeckTone.Normal),
            "section" => new(StreamDeckIcon.None, string.Empty, key.Argument?.ToUpperInvariant(), _vm.Live.HasSectionKeys ? StreamDeckTone.Normal : StreamDeckTone.Dim),
            "item" => ItemFace(key.ItemIndex ?? -1),
            "message" => new(StreamDeckIcon.Message, key.Argument ?? string.Empty, null,
                _vm.Stage.Message == key.Argument ? StreamDeckTone.Warning : StreamDeckTone.Normal),
            "clear-message" => new(StreamDeckIcon.ClearMessage, Loc.T("Clear message"), null, _vm.Stage.HasMessage ? StreamDeckTone.Warning : StreamDeckTone.Dim),
            "captions" => new(StreamDeckIcon.None, Loc.T("Captions"), "CC", _vm.Captions.IsOn ? StreamDeckTone.Warning : StreamDeckTone.Normal),
            "stopwatch" => new(StreamDeckIcon.None, Loc.T("Stopwatch"), _vm.Stage.Stopwatch, _vm.Stage.IsStopwatchRunning ? StreamDeckTone.Warning : StreamDeckTone.Normal),
            "stopwatch-reset" => new(StreamDeckIcon.Clear, Loc.T("Reset watch"), null, _vm.Stage.HasStopwatch ? StreamDeckTone.Normal : StreamDeckTone.Dim),
            "stopwatch-restart" => new(StreamDeckIcon.None, Loc.T("Restart watch"), _vm.Stage.Stopwatch, StreamDeckTone.Normal),
            "music" => new(StreamDeckIcon.None, Loc.T("Music"), null, _vm.Music.IsOn ? StreamDeckTone.Live : StreamDeckTone.Normal),
            "music-play" => new(StreamDeckIcon.None, key.Argument ?? string.Empty, null, StreamDeckTone.Normal),
            "music-stop" => new(StreamDeckIcon.None, Loc.T("Music off"), null, StreamDeckTone.Normal),
            "music-next" => new(StreamDeckIcon.Next, Loc.T("Music"), null, StreamDeckTone.Normal),
            "signal" => new(StreamDeckIcon.Message, key.Argument ?? string.Empty, null, StreamDeckTone.Normal),
            "transpose-up" => new(StreamDeckIcon.None, Loc.T("Chords up"), "♯", _vm.Stage.IsTransposed ? StreamDeckTone.Warning : StreamDeckTone.Normal),
            "transpose-down" => new(StreamDeckIcon.None, Loc.T("Chords down"), "♭", _vm.Stage.IsTransposed ? StreamDeckTone.Warning : StreamDeckTone.Normal),
            "transpose-reset" => new(StreamDeckIcon.None, Loc.T("As written"), _vm.Stage.Transpose.ToString("+0;-0;0", System.Globalization.CultureInfo.CurrentCulture), _vm.Stage.IsTransposed ? StreamDeckTone.Warning : StreamDeckTone.Dim),
            _ => StreamDeckFace.Blank,
        };
    }

    private StreamDeckFace ItemFace(int index)
    {
        var number = (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (index < 0 || index >= _vm.ScheduleItems.Count)
        {
            return new(StreamDeckIcon.None, string.Empty, number, StreamDeckTone.Dim);
        }

        var item = _vm.ScheduleItems[index];
        return new(StreamDeckIcon.None, item.Title, number, ReferenceEquals(item, _vm.Live.Item) ? StreamDeckTone.Live : StreamDeckTone.Normal);
    }

    public void Dispose()
    {
        _retry.Stop();
        Disconnect(clear: true);
    }
}
