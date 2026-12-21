using System.Text.Json.Serialization;

namespace ChurchLive.Shared;

/// <summary>Root configuration, stored as JSON in <see cref="AppPaths.ConfigFile"/>.</summary>
public sealed class ChurchLiveConfig
{
    public AtemConfig Atem { get; set; } = new();
    public EngineConfig Engine { get; set; } = new();
    public PtzConfig Ptz { get; set; } = new();
    public PreviewConfig Preview { get; set; } = new();
    public List<CameraConfig> Cameras { get; set; } =
    [
        new() { AtemInputId = 1, Name = "Camera 1" },
        new() { AtemInputId = 2, Name = "Camera 2" },
        new() { AtemInputId = 3, Name = "Camera 3" },
        new() { AtemInputId = 4, Name = "Camera 4" },
    ];
}

public sealed class AtemConfig
{
    /// <summary>IP address of the ATEM switcher.</summary>
    public string Address { get; set; } = "192.168.10.240";

    /// <summary>Use the built-in simulator instead of real hardware (development without an ATEM).</summary>
    public bool UseSimulator { get; set; }

    /// <summary>Seconds between reconnect attempts.</summary>
    public int ReconnectIntervalSeconds { get; set; } = 2;
}

public sealed class PtzConfig
{
    /// <summary>
    /// Minimum time between two commands to one camera. Panasonic's interface spec asks for 130 ms; the HE70-series
    /// summary allows 45 ms over IP. Start safe and lower it only after testing with the real cameras.
    /// </summary>
    public int MinCommandIntervalMs { get; set; } = 130;

    /// <summary>Seconds between status polls (online check and zoom position).</summary>
    public int PollIntervalSeconds { get; set; } = 2;

    /// <summary>Simulate every PTZ camera that has an address (testing without cameras).</summary>
    public bool UseSimulator { get; set; }
}

public sealed class PreviewConfig
{
    /// <summary>Show live pictures of the cameras in the camera tiles and the Preview monitor.</summary>
    public bool CameraPreviews { get; set; } = true;

    /// <summary>
    /// MJPEG preview URL of a PTZ camera; {ip} is replaced by the camera's address. The default is the Panasonic
    /// AW-series preview stream (640x360, 15 fps). A camera can override it with <see cref="CameraConfig.PreviewUrl"/>.
    /// </summary>
    public string MjpegUrlTemplate { get; set; } = "http://{ip}/cgi-bin/mjpeg?resolution=640&framerate=15";

    /// <summary>Most frames per second decoded per camera (keeps CPU use low).</summary>
    public int MaxFps { get; set; } = 10;
}

public sealed class CameraConfig
{
    /// <summary>ATEM input id (1-4 are the HDMI inputs on an ATEM Mini Pro).</summary>
    public long AtemInputId { get; set; }

    public string Name { get; set; } = "";

    /// <summary>IP address of a Panasonic PTZ camera on this input; empty = not a PTZ camera.</summary>
    public string PtzAddress { get; set; } = "";

    /// <summary>MJPEG preview URL for this camera; empty = built from <see cref="PreviewConfig.MjpegUrlTemplate"/>.</summary>
    public string PreviewUrl { get; set; } = "";

    /// <summary>Preset names shown on the preset buttons, by preset number (1-8).</summary>
    public Dictionary<int, string> PresetNames { get; set; } = [];
}

public sealed class EngineConfig
{
    /// <summary>
    /// Media Foundation device name of the program feed (the ATEM USB webcam output).
    /// Empty = first video capture device.
    /// </summary>
    public string VideoDeviceName { get; set; } = "Blackmagic Design";

    /// <summary>WASAPI device id for program audio. Empty = default recording device.</summary>
    public string AudioDeviceId { get; set; } = "";

    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public int Framerate { get; set; } = 30;

    /// <summary>Video bitrate in kbit/s (CBR).</summary>
    public int VideoBitrateKbps { get; set; } = 6000;

    /// <summary>Keyframe interval in seconds (YouTube and Facebook require 2 s or less).</summary>
    public int KeyframeIntervalSeconds { get; set; } = 2;

    /// <summary>Audio bitrate in kbit/s.</summary>
    public int AudioBitrateKbps { get; set; } = 160;

    /// <summary>Text viewers see on the slate while the ATEM feed is missing (set it in the congregation's language).</summary>
    public string SlateText { get; set; } = "We'll be right back";

    /// <summary>
    /// Forces a specific GStreamer H.264 encoder element (e.g. "qsvh264enc").
    /// Empty = pick the best available automatically.
    /// </summary>
    public string ForcedEncoder { get; set; } = "";

    /// <summary>
    /// Share a small copy (640x360, 10 fps) of the outgoing picture with the UI's Program monitor.
    /// Runs on a separate, leaky branch, so it can never slow down the stream.
    /// </summary>
    public bool ProgramPreview { get; set; } = true;

    public StreamTargetConfig YouTube { get; set; } = new()
    {
        Name = "YouTube",
        ServerUrl = "rtmps://a.rtmps.youtube.com/live2",
    };
}

public sealed class StreamTargetConfig
{
    public string Name { get; set; } = "";

    /// <summary>Ingest server URL without the stream key.</summary>
    public string ServerUrl { get; set; } = "";

    /// <summary>Stream key encrypted with Windows DPAPI (base64). Never stored in plain text.</summary>
    public string ProtectedStreamKey { get; set; } = "";

    [JsonIgnore]
    public bool HasKey => !string.IsNullOrEmpty(ProtectedStreamKey);
}
