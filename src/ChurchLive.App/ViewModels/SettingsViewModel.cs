using System.Collections.ObjectModel;
using System.Net;
using Avalonia.Threading;
using ChurchLive.Core.Engine;
using ChurchLive.Shared;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChurchLive.App.ViewModels;

/// <summary>One choice in a device list. <see cref="Id"/> is what the config stores.</summary>
public sealed record DeviceOption(string Id, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class CameraSettingsViewModel : ObservableObject
{
    public required int Number { get; init; }
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private decimal? _atemInput = 1;
    [ObservableProperty] private string _ptzAddress = "";
}

/// <summary>
/// Editable copy of the configuration for the settings window. Nothing touches the real config until
/// <see cref="ApplyTo"/>, so Cancel never leaves half-applied settings behind.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    /// <summary>Show live camera pictures (network preview of the PTZ cameras).</summary>
    [ObservableProperty] private bool _cameraPreviews = true;

    private const string AutomaticEncoder = "";
    private readonly EngineSupervisor? _engine;
    private readonly string _savedVideoDevice;
    private readonly string _savedAudioDevice;

    public SettingsViewModel(ChurchLiveConfig config, EngineSupervisor? engine)
    {
        _engine = engine;
        AtemAddress = config.Atem.Address;
        UseSimulator = config.Atem.UseSimulator;
        AtemHardwareAvailable = AtemSupport.HardwareAvailable;

        var n = 1;
        foreach (var cam in config.Cameras.Take(4))
        {
            Cameras.Add(new CameraSettingsViewModel { Number = n++, Name = cam.Name, AtemInput = cam.AtemInputId, PtzAddress = cam.PtzAddress });
        }

        PtzSimulator = config.Ptz.UseSimulator;
        CameraPreviews = config.Preview.CameraPreviews;
        PtzIntervalMs = config.Ptz.MinCommandIntervalMs;

        _savedVideoDevice = config.Engine.VideoDeviceName;
        _savedAudioDevice = config.Engine.AudioDeviceId;
        VideoBitrateKbps = config.Engine.VideoBitrateKbps;
        SlateText = config.Engine.SlateText;

        Encoders.Add(new DeviceOption(AutomaticEncoder, "Automatic (best for this PC)"));
        foreach (var (element, label) in KnownEncoders) Encoders.Add(new DeviceOption(element, label));
        SelectedEncoder = Encoders.FirstOrDefault(e => e.Id == config.Engine.ForcedEncoder) ?? Encoders[0];

        YouTubeServer = config.Engine.YouTube.ServerUrl;
        YouTubeKeyHint = config.Engine.YouTube.HasKey ? "A key is saved. Leave the field empty to keep it." : "No key saved yet.";

        FillDevices();
        if (_engine is not null)
        {
            _engine.DevicesChanged += OnDevicesChanged;
            _ = RefreshDevicesAsync();
        }
    }

    /// <summary>Encoders the engine knows (same order as its automatic choice).</summary>
    private static readonly (string Element, string Label)[] KnownEncoders =
    [
        ("qsvh264enc", "Intel QuickSync"),
        ("nvd3d11h264enc", "NVIDIA NVENC"),
        ("amfh264enc", "AMD AMF"),
        ("mfh264enc", "Windows Media Foundation"),
        ("openh264enc", "OpenH264 (software)"),
    ];

    // ---------------------------------------------------------------- ATEM

    [ObservableProperty] private string _atemAddress = "";
    [ObservableProperty] private bool _useSimulator;
    public bool AtemHardwareAvailable { get; }

    // ---------------------------------------------------------------- cameras

    public ObservableCollection<CameraSettingsViewModel> Cameras { get; } = [];
    [ObservableProperty] private bool _ptzSimulator;
    [ObservableProperty] private decimal? _ptzIntervalMs = 130;

    // ---------------------------------------------------------------- video and audio

    public ObservableCollection<DeviceOption> VideoDevices { get; } = [];
    public ObservableCollection<DeviceOption> AudioDevices { get; } = [];
    [ObservableProperty] private DeviceOption? _selectedVideoDevice;
    [ObservableProperty] private DeviceOption? _selectedAudioDevice;
    [ObservableProperty] private string _deviceStatus = "Looking for devices…";

    // ---------------------------------------------------------------- stream

    public ObservableCollection<DeviceOption> Encoders { get; } = [];
    [ObservableProperty] private DeviceOption? _selectedEncoder;
    [ObservableProperty] private decimal? _videoBitrateKbps = 6000;
    [ObservableProperty] private string _slateText = "";
    [ObservableProperty] private string _youTubeServer = "";
    [ObservableProperty] private string _youTubeKey = "";
    [ObservableProperty] private string _youTubeKeyHint = "";

    [ObservableProperty] private string _error = "";

    [RelayCommand]
    private Task RefreshDevicesAsync()
    {
        DeviceStatus = "Looking for devices…";
        return _engine?.RequestDevicesAsync() ?? Task.CompletedTask;
    }

    private void OnDevicesChanged() => Dispatcher.UIThread.Post(FillDevices);

    private void FillDevices()
    {
        var keepVideo = SelectedVideoDevice?.Id ?? _savedVideoDevice;
        var keepAudio = SelectedAudioDevice?.Id ?? _savedAudioDevice;
        var video = _engine?.VideoDevices ?? [];
        var audio = _engine?.AudioDevices ?? [];

        VideoDevices.Clear();
        VideoDevices.Add(new DeviceOption("", "First video capture device"));
        foreach (var d in video) VideoDevices.Add(new DeviceOption(d.Id, d.Name));
        // The config may name a device that is unplugged right now (or matched by a name prefix): keep it selectable.
        if (keepVideo.Length > 0 && VideoDevices.All(d => d.Id != keepVideo)) VideoDevices.Add(new DeviceOption(keepVideo, keepVideo + " (not connected)"));
        SelectedVideoDevice = VideoDevices.First(d => d.Id == keepVideo);

        AudioDevices.Clear();
        AudioDevices.Add(new DeviceOption("", "Default recording device"));
        foreach (var d in audio) AudioDevices.Add(new DeviceOption(d.Id, d.Name));
        if (keepAudio.Length > 0 && AudioDevices.All(d => d.Id != keepAudio)) AudioDevices.Add(new DeviceOption(keepAudio, "Saved device (not connected)"));
        SelectedAudioDevice = AudioDevices.First(d => d.Id == keepAudio);

        DeviceStatus = _engine is null ? "" : video.Count + audio.Count == 0 ? "No devices reported yet." : $"{video.Count} video, {audio.Count} audio devices found.";
    }

    /// <summary>Returns null when the input is valid, otherwise a message for the operator.</summary>
    public string? Validate()
    {
        if (!UseSimulator && !IPAddress.TryParse(AtemAddress.Trim(), out _)) return "ATEM: enter a valid IP address (e.g. 192.168.10.240).";
        foreach (var cam in Cameras)
        {
            if (string.IsNullOrWhiteSpace(cam.Name)) return $"Camera {cam.Number}: enter a name.";
            if (cam.AtemInput is null or < 1 or > 40) return $"Camera {cam.Number}: the ATEM input must be 1–40.";
            if (cam.PtzAddress.Trim().Length > 0 && !IPAddress.TryParse(cam.PtzAddress.Trim(), out _)) return $"Camera {cam.Number}: the PTZ address is not a valid IP address.";
        }

        if (PtzIntervalMs is null or < 20 or > 1000) return "PTZ command interval must be 20–1000 ms.";
        if (VideoBitrateKbps is null or < 1000 or > 20000) return "Video bitrate must be 1000–20000 kbit/s.";
        var server = YouTubeServer.Trim();
        if (!server.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase) && !server.StartsWith("rtmps://", StringComparison.OrdinalIgnoreCase))
            return "YouTube: the server must start with rtmp:// or rtmps://";
        if (YouTubeKey.Trim().Length > 0 && !OperatingSystem.IsWindows()) return "Encrypted key storage is only available on Windows for now.";
        return null;
    }

    /// <summary>Copies the edited values into <paramref name="config"/>. Returns true when the ATEM connection must restart.</summary>
    public bool ApplyTo(ChurchLiveConfig config)
    {
        if (_engine is not null) _engine.DevicesChanged -= OnDevicesChanged;

        var address = AtemAddress.Trim();
        var atemChanged = address != config.Atem.Address || UseSimulator != config.Atem.UseSimulator;
        config.Atem.Address = address;
        config.Atem.UseSimulator = UseSimulator;

        config.Cameras = Cameras.Select(c => new CameraConfig
        {
            Name = c.Name.Trim(),
            AtemInputId = (long)(c.AtemInput ?? c.Number),
            PtzAddress = c.PtzAddress.Trim(),
            PresetNames = config.Cameras.ElementAtOrDefault(c.Number - 1)?.PresetNames ?? [],
            PreviewUrl = config.Cameras.ElementAtOrDefault(c.Number - 1)?.PreviewUrl ?? "",
        }).ToList();

        config.Ptz.UseSimulator = PtzSimulator;
        config.Preview.CameraPreviews = CameraPreviews;
        config.Ptz.MinCommandIntervalMs = (int)(PtzIntervalMs ?? 130);

        config.Engine.VideoDeviceName = SelectedVideoDevice?.Id ?? "";
        config.Engine.AudioDeviceId = SelectedAudioDevice?.Id ?? "";
        config.Engine.VideoBitrateKbps = (int)(VideoBitrateKbps ?? 6000);
        config.Engine.ForcedEncoder = SelectedEncoder?.Id ?? AutomaticEncoder;
        config.Engine.SlateText = string.IsNullOrWhiteSpace(SlateText) ? new EngineConfig().SlateText : SlateText.Trim();
        config.Engine.YouTube.ServerUrl = YouTubeServer.Trim();
        var key = YouTubeKey.Trim();
        if (key.Length > 0 && OperatingSystem.IsWindows())
        {
            config.Engine.YouTube.ProtectedStreamKey = SecretProtector.Protect(key);
        }

        return atemChanged;
    }

    public void Detach()
    {
        if (_engine is not null) _engine.DevicesChanged -= OnDevicesChanged;
    }
}
