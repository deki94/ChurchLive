using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ChurchLive.App.Video;
using ChurchLive.Core.Atem;
using ChurchLive.Core.Engine;
using ChurchLive.Core.Ptz;
using ChurchLive.Shared;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChurchLive.App.ViewModels;

public enum Health { Off, Ok, Warning, Error }

/// <summary>
/// State and commands of the main window. Service events arrive on background threads and are
/// marshalled to the UI thread in <see cref="ScheduleRefresh"/>; the view model never blocks the UI.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly ChurchLiveConfig _config;
    private readonly AtemService _atem;
    private readonly EngineSupervisor _engine;
    private readonly PtzService _ptz;
    private int _refreshPending;
    private bool _atemWasConnected;
    private readonly List<CameraFeed> _feeds = [];
    private readonly ProgramFeed _programFeed;

    public MainViewModel(ChurchLiveConfig config, AtemService atem, EngineSupervisor engine, PtzService ptz)
    {
        _config = config;
        _atem = atem;
        _engine = engine;
        _ptz = ptz;
        Ptz = new PtzViewModel(config, ptz, () => ConfigStore.Save(_config));

        BuildCameraTiles();
        _programFeed = new ProgramFeed(bitmap =>
        {
            EngineImage = bitmap;
            UpdateMonitors();
        });

        foreach (var seconds in new[] { 0.5, 1.0, 1.5, 2.0 })
        {
            TransitionOptions.Add(new TransitionOptionViewModel(seconds, s => TransitionSeconds = s) { IsActive = seconds == TransitionSeconds });
        }

        _atem.Changed += ScheduleRefresh;
        _engine.Changed += ScheduleRefresh;
        _ptz.Changed += ScheduleRefresh;

        var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        clock.Tick += (_, _) => UpdateClock();
        clock.Start();
        UpdateClock();
        Refresh();
    }

    public ObservableCollection<CameraTileViewModel> Cameras { get; } = [];

    public PtzViewModel Ptz { get; }

    private bool AtemSimulated => _config.Atem.UseSimulator || !AtemSupport.HardwareAvailable;

    private void BuildCameraTiles()
    {
        StopFeeds();
        Cameras.Clear();
        var n = 1;
        foreach (var cam in _config.Cameras.Take(4))
        {
            var tile = new CameraTileViewModel(n++, cam.AtemInputId, cam.Name, SelectCamera);
            Cameras.Add(tile);
            StartFeed(tile, cam);
        }
    }

    private void StartFeed(CameraTileViewModel tile, CameraConfig cam)
    {
        var url = PreviewUrlFor(cam);
        tile.HasFeed = url != null;
        if (url is null) return;

        tile.FeedStatus = "Connecting…";
        _feeds.Add(new CameraFeed(url, _config.Preview.MaxFps,
            bitmap =>
            {
                tile.Image = bitmap;
                UpdateMonitors();
            },
            receiving =>
            {
                tile.FeedStatus = receiving ? "" : "No picture";
                UpdateMonitors();
            }));
    }

    /// <summary>Network preview of a camera: its own URL, or the PTZ address in the URL template; null = none.</summary>
    private string? PreviewUrlFor(CameraConfig cam)
    {
        if (!_config.Preview.CameraPreviews) return null;
        if (!string.IsNullOrWhiteSpace(cam.PreviewUrl)) return cam.PreviewUrl.Trim();
        // Simulated PTZ cameras have no picture to show.
        if (string.IsNullOrWhiteSpace(cam.PtzAddress) || _config.Ptz.UseSimulator) return null;
        return _config.Preview.MjpegUrlTemplate.Replace("{ip}", cam.PtzAddress.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private void StopFeeds()
    {
        foreach (var tile in Cameras) tile.Image = null;
        foreach (var feed in _feeds) _ = feed.DisposeAsync().AsTask();
        _feeds.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        _programFeed.Dispose();
        var feeds = _feeds.ToArray();
        _feeds.Clear();
        foreach (var feed in feeds) await feed.DisposeAsync();
    }

    public ObservableCollection<TransitionOptionViewModel> TransitionOptions { get; } = [];

    /// <summary>Shows the settings window; set by the view. Returns true when the user saved.</summary>
    public Func<SettingsViewModel, Task<bool>>? ShowSettingsDialog { get; set; }

    // ---------------------------------------------------------------- top bar

    [ObservableProperty] private string _atemLabel = "ATEM";
    [ObservableProperty] private Health _atemHealth = Health.Off;
    [ObservableProperty] private string _atemTooltip = "";
    [ObservableProperty] private string _clock = "";
    [ObservableProperty] private string _liveDuration = "00:00:00";

    // ---------------------------------------------------------------- monitors

    [ObservableProperty] private string _previewTitle = "";
    [ObservableProperty] private string _programTitle = "";
    [ObservableProperty] private bool _isOnAir;

    /// <summary>Picture of the camera on the ATEM's preview bus.</summary>
    [ObservableProperty] private Bitmap? _previewImage;

    /// <summary>Program picture: what the engine sends while streaming, else the program camera's preview.</summary>
    [ObservableProperty] private Bitmap? _programImage;

    /// <summary>Where the Program picture comes from, shown in the monitor's corner.</summary>
    [ObservableProperty] private string _programImageSource = "";

    [ObservableProperty] private string _previewHint = "";
    [ObservableProperty] private string _programHint = "";

    private Bitmap? EngineImage { get; set; }

    // ---------------------------------------------------------------- transitions

    [ObservableProperty] private bool _directCut;
    [ObservableProperty] private double _transitionSeconds = 1.0;
    [ObservableProperty] private bool _inTransition;

    public string TransitionLabel => $"{TransitionSeconds:0.0} s";

    partial void OnTransitionSecondsChanged(double value)
    {
        OnPropertyChanged(nameof(TransitionLabel));
        foreach (var option in TransitionOptions) option.IsActive = option.Seconds == value;
        _ = _atem.SetMixRateAsync((int)Math.Round(value * _config.Engine.Framerate));
    }

    // ---------------------------------------------------------------- stream

    [ObservableProperty] private Health _youTubeHealth = Health.Off;
    [ObservableProperty] private string _youTubeStatus = "Off";
    [ObservableProperty] private string _youTubeBitrate = "";
    [ObservableProperty] private string _streamMessage = "";
    [ObservableProperty] private string _engineInfo = "";
    [ObservableProperty] private bool _wantsStreaming;
    [ObservableProperty] private bool _hasStreamKey;

    // ---------------------------------------------------------------- commands

    private Task SelectCamera(CameraTileViewModel? cam)
    {
        if (cam is null) return Task.CompletedTask;
        return DirectCut ? _atem.SetProgramAsync(cam.AtemInputId) : _atem.SetPreviewAsync(cam.AtemInputId);
    }

    [RelayCommand]
    private Task SelectCameraByNumber(string? number)
    {
        var cam = Cameras.FirstOrDefault(c => c.Number.ToString() == number);
        return SelectCamera(cam);
    }

    [RelayCommand]
    private Task Cut() => _atem.CutAsync();

    [RelayCommand]
    private Task Auto() => _atem.AutoAsync();

    [RelayCommand]
    private Task StartStream()
    {
        if (!_config.Engine.YouTube.HasKey)
        {
            StreamMessage = "Enter the stream key first (Settings).";
            return Task.CompletedTask;
        }

        return _engine.StartStreamAsync();
    }

    [RelayCommand]
    private Task StopStream() => _engine.StopStreamAsync();

    [RelayCommand]
    private async Task OpenSettings()
    {
        if (ShowSettingsDialog is null) return;
        var settings = new SettingsViewModel(_config, _engine);
        if (!await ShowSettingsDialog(settings)) return;

        var atemChanged = settings.ApplyTo(_config);
        ConfigStore.Save(_config);
        BuildCameraTiles();
        _ptz.Configure(_config);
        Ptz.RebuildChips();
        if (atemChanged) _atem.Reconnect();
        StreamMessage = "";
        Refresh();
    }

    // ---------------------------------------------------------------- refresh

    /// <summary>Coalesces bursts of service events into one UI refresh.</summary>
    private void ScheduleRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPending, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _refreshPending, 0);
            Refresh();
        });
    }

    private void Refresh()
    {
        RefreshAtem();
        RefreshStream();
    }

    private void RefreshAtem()
    {
        var name = _atem.ProductName + (AtemSimulated && !_atem.ProductName.Contains("simul") ? " (simulator)" : "");
        switch (_atem.ConnectionState)
        {
            case AtemConnectionState.Connected:
                AtemHealth = Health.Ok;
                AtemLabel = name;
                AtemTooltip = $"Connected ({_config.Atem.Address})";
                break;
            case AtemConnectionState.Connecting:
                AtemHealth = Health.Warning;
                AtemLabel = "ATEM: connecting…";
                AtemTooltip = _atem.LastError ?? _config.Atem.Address;
                break;
            default:
                AtemHealth = Health.Error;
                AtemLabel = "ATEM disconnected";
                AtemTooltip = _atem.LastError ?? "";
                break;
        }

        var connected = _atem.ConnectionState == AtemConnectionState.Connected;
        if (connected && !_atemWasConnected)
        {
            // Apply the operator's mix duration to a freshly (re)connected switcher.
            _ = _atem.SetMixRateAsync((int)Math.Round(TransitionSeconds * _config.Engine.Framerate));
        }

        _atemWasConnected = connected;
        var program = connected ? _atem.ProgramInput : 0;
        var preview = connected ? _atem.PreviewInput : 0;
        InTransition = connected && _atem.InTransition;

        foreach (var cam in Cameras)
        {
            cam.IsProgram = cam.AtemInputId == program;
            cam.IsPreview = cam.AtemInputId == preview;
            cam.Subtitle = SubtitleFor(cam.AtemInputId);
        }

        PreviewTitle = TitleFor(preview);

        // PTZ follows preview: the operator frames the next shot before cutting to it. Without an ATEM the PTZ panel
        // keeps working with the camera chosen last (or picked in the PTZ header).
        if (connected) Ptz.FollowPreview(Cameras.FirstOrDefault(c => c.AtemInputId == preview)?.Number ?? 0);
        else Ptz.Refresh();
        ProgramTitle = TitleFor(program);
        UpdateMonitors();
    }

    /// <summary>Puts the right pictures on the Preview and Program monitors. UI thread.</summary>
    private void UpdateMonitors()
    {
        var connected = _atem.ConnectionState == AtemConnectionState.Connected;
        var previewTile = connected ? Cameras.FirstOrDefault(c => c.IsPreview) : null;
        var programTile = connected ? Cameras.FirstOrDefault(c => c.IsProgram) : null;

        PreviewImage = previewTile?.Image;
        PreviewHint = MonitorHint(connected, previewTile);

        if (EngineImage != null)
        {
            ProgramImage = EngineImage;
            ProgramImageSource = "Outgoing stream";
            ProgramHint = "";
        }
        else
        {
            ProgramImage = programTile?.Image;
            ProgramImageSource = ProgramImage != null ? "Camera preview (not streaming)" : "";
            ProgramHint = MonitorHint(connected, programTile);
        }
    }

    private string MonitorHint(bool connected, CameraTileViewModel? tile)
    {
        if (!connected) return "ATEM not connected";
        if (tile is null) return "Input without a camera tile";
        if (tile.Image != null) return "";
        if (!tile.HasFeed) return _config.Ptz.UseSimulator ? "Simulated camera (no picture)" : "No camera preview configured";
        return tile.FeedStatus == "" ? "Waiting for picture…" : tile.FeedStatus;
    }

    private string SubtitleFor(long inputId)
        => _atem.Inputs.FirstOrDefault(i => i.Id == inputId)?.LongName ?? "";

    private string TitleFor(long inputId)
    {
        if (inputId == 0) return "—";
        var cam = Cameras.FirstOrDefault(c => c.AtemInputId == inputId);
        var sub = SubtitleFor(inputId);
        var name = cam?.Name ?? $"Input {inputId}";
        return string.IsNullOrEmpty(sub) ? name : $"{name} – {sub}";
    }

    private void RefreshStream()
    {
        HasStreamKey = _config.Engine.YouTube.HasKey;
        var link = _engine.Link;
        var s = _engine.Status;

        if (link != EngineLink.Connected || s is null)
        {
            YouTubeHealth = link == EngineLink.Restarting ? Health.Error : Health.Warning;
            YouTubeStatus = link == EngineLink.Restarting ? "Engine restarting" : "Starting engine…";
            YouTubeBitrate = "";
            IsOnAir = false;
            EngineInfo = "";
            return;
        }

        WantsStreaming = s.WantsStreaming == true;
        (YouTubeHealth, YouTubeStatus) = s.State switch
        {
            StreamState.Live => (Health.Ok, "Live"),
            StreamState.Starting => (Health.Warning, "Connecting…"),
            StreamState.Reconnecting => (Health.Error, $"Reconnecting (attempt {s.ReconnectAttempt})"),
            StreamState.Stopping => (Health.Warning, "Stopping…"),
            _ => (Health.Off, "Off"),
        };
        YouTubeBitrate = s.State == StreamState.Live ? $"{s.BitrateKbps} kbps" : "";
        IsOnAir = s.State == StreamState.Live;
        if (!string.IsNullOrEmpty(s.Message) || s.State != StreamState.Idle) StreamMessage = s.Message ?? "";
        EngineInfo = s.Encoder is null ? "" : $"{s.Encoder} · {s.VideoSource} · {s.AudioSource}";
        _liveSince = s.LiveSince;
    }

    private DateTimeOffset? _liveSince;

    private void UpdateClock()
    {
        Clock = DateTime.Now.ToString("HH:mm:ss");
        LiveDuration = _liveSince is { } since && IsOnAir
            ? (DateTimeOffset.Now - since).ToString(@"hh\:mm\:ss")
            : "00:00:00";
    }
}
