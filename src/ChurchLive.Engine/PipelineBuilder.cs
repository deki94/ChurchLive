using System.Globalization;
using System.Text;
using ChurchLive.Shared;

namespace ChurchLive.Engine;

/// <summary>One H.264 encoder candidate and how to configure it.</summary>
internal sealed record VideoEncoder(string Element, string Label, Func<EngineConfig, string> Build, string InputFormat = "NV12");

/// <summary>Inputs that decide how a pipeline attempt is built.</summary>
internal sealed record PipelinePlan(
    VideoEncoder Encoder,
    string AacEncoder,
    bool UseVideoFallback,
    bool UseAudioFallback,
    string OutputLocation,
    bool WithPreview);

/// <summary>
/// Builds gst-launch descriptions for the MVP program stream:
/// ATEM USB (UVC) video + audio -> H.264 + AAC -> FLV -> RTMP(S) or a local file.
/// Element names (video_src, audio_src, venc, aenc, meter, sink) are used by <see cref="StreamSession"/>
/// to find out which part failed.
/// </summary>
internal static class PipelineBuilder
{
    public const string VideoSourceName = "video_src";
    public const string AudioSourceName = "audio_src";
    public const string VideoEncoderName = "venc";
    public const string AudioEncoderName = "aenc";
    public const string MeterName = "meter";
    public const string PreviewTapName = PreviewPrefix + "tap";

    /// <summary>Every element of the Program preview branch has a name with this prefix.</summary>
    public const string PreviewPrefix = "pv_";

    /// <summary>
    /// Hardware encoders first, so the same build picks the best option on any PC:
    /// Intel QuickSync, NVIDIA NVENC, AMD AMF, the Windows Media Foundation encoder (uses whatever
    /// hardware Windows exposes), and OpenH264 (software, BSD-licensed) as last resort.
    /// </summary>
    public static readonly IReadOnlyList<VideoEncoder> VideoEncoders =
    [
        new("qsvh264enc", "Intel QuickSync",
            c => $"qsvh264enc name={VideoEncoderName} bitrate={c.VideoBitrateKbps} rate-control=cbr gop-size={Gop(c)}"),
        new("nvd3d11h264enc", "NVIDIA NVENC",
            c => $"nvd3d11h264enc name={VideoEncoderName} bitrate={c.VideoBitrateKbps} rc-mode=cbr gop-size={Gop(c)}"),
        new("nvh264enc", "NVIDIA NVENC (CUDA)",
            c => $"nvh264enc name={VideoEncoderName} bitrate={c.VideoBitrateKbps} rc-mode=cbr gop-size={Gop(c)}"),
        new("amfh264enc", "AMD AMF",
            c => $"amfh264enc name={VideoEncoderName} bitrate={c.VideoBitrateKbps} rate-control=cbr gop-size={Gop(c)}"),
        new("mfh264enc", "Windows Media Foundation",
            c => $"mfh264enc name={VideoEncoderName} bitrate={c.VideoBitrateKbps} rc-mode=cbr gop-size={Gop(c)}"),
        new("openh264enc", "OpenH264 (software)",
            c => $"openh264enc name={VideoEncoderName} bitrate={c.VideoBitrateKbps * 1000} rate-control=bitrate gop-size={Gop(c)} complexity=low",
            InputFormat: "I420"),
    ];

    /// <summary>AAC encoders in order of preference; mfaacenc ships with Windows and carries its own patent license.</summary>
    public static readonly IReadOnlyList<string> AacEncoders = ["mfaacenc", "avenc_aac", "voaacenc"];

    private static int Gop(EngineConfig c) => Math.Max(1, c.Framerate * c.KeyframeIntervalSeconds);

    public static string Build(EngineConfig c, PipelinePlan plan)
    {
        var sb = new StringBuilder();
        var rawCaps = string.Create(CultureInfo.InvariantCulture,
            $"video/x-raw,width={c.Width},height={c.Height},framerate={c.Framerate}/1");

        // ---- video
        if (plan.UseVideoFallback)
        {
            // Keeps the stream alive with a slate when the ATEM USB feed is missing.
            sb.Append($"videotestsrc name={VideoSourceName} is-live=true pattern=black ! {rawCaps} ! ");
            sb.Append($"textoverlay text=\"{Escape(c.SlateText)}\" valignment=center halignment=center font-desc=\"Sans 40\" ! ");
        }
        else
        {
            var device = string.IsNullOrWhiteSpace(c.VideoDeviceName) ? "" : $" device-name=\"{Escape(c.VideoDeviceName)}\"";
            sb.Append($"mfvideosrc name={VideoSourceName}{device} ! ");
            // Leaky queue: if anything downstream stalls we drop old frames instead of building latency.
            sb.Append("queue max-size-buffers=3 leaky=downstream ! decodebin ! ");
            sb.Append("videorate ! videoscale ! ");
        }

        sb.Append($"videoconvert ! video/x-raw,format={plan.Encoder.InputFormat},width={c.Width},height={c.Height},framerate={c.Framerate}/1 ! ");
        if (plan.WithPreview)
        {
            // Small copy for the UI's Program monitor. The branch's queue holds one frame and drops the rest, and its
            // sink never syncs or waits, so the preview can not hold back the encoder.
            sb.Append($"tee name={PreviewPrefix}tee {PreviewPrefix}tee. ! ");
        }

        sb.Append("queue max-size-buffers=4 leaky=downstream ! ");
        sb.Append(plan.Encoder.Build(c)).Append(" ! ");
        sb.Append("h264parse config-interval=-1 ! video/x-h264,stream-format=avc,alignment=au ! ");
        sb.Append("queue max-size-time=2000000000 max-size-buffers=0 max-size-bytes=0 ! mux. ");

        if (plan.WithPreview)
        {
            const string p = PreviewPrefix;
            sb.Append($"{p}tee. ! queue name={p}queue max-size-buffers=1 max-size-bytes=0 max-size-time=0 leaky=downstream ! ");
            sb.Append($"videorate name={p}rate drop-only=true ! video/x-raw,framerate=10/1 ! videoscale name={p}scale ! videoconvert name={p}convert ! ");
            sb.Append(string.Create(CultureInfo.InvariantCulture,
                $"video/x-raw,format=BGRA,width={PreviewFrameBuffer.Width},height={PreviewFrameBuffer.Height},pixel-aspect-ratio=1/1 ! "));
            sb.Append($"identity name={PreviewTapName} signal-handoffs=true silent=true ! fakesink name={p}sink sync=false async=false ");
        }

        // ---- audio
        if (plan.UseAudioFallback)
        {
            sb.Append($"audiotestsrc name={AudioSourceName} is-live=true wave=silence ! ");
        }
        else
        {
            var device = string.IsNullOrWhiteSpace(c.AudioDeviceId) ? "" : $" device=\"{Escape(c.AudioDeviceId)}\"";
            sb.Append($"wasapi2src name={AudioSourceName} low-latency=true{device} ! ");
        }

        sb.Append("audioconvert ! audioresample ! audio/x-raw,rate=48000,channels=2 ! ");
        sb.Append("queue max-size-time=1000000000 max-size-buffers=0 max-size-bytes=0 leaky=downstream ! ");
        sb.Append(BuildAac(plan.AacEncoder, c.AudioBitrateKbps)).Append(" ! aacparse ! ");
        sb.Append("queue max-size-time=2000000000 max-size-buffers=0 max-size-bytes=0 ! mux. ");

        // ---- mux + output
        sb.Append("flvmux name=mux streamable=true latency=100000000 ! ");
        sb.Append($"identity name={MeterName} signal-handoffs=true silent=true ! ");
        sb.Append(BuildSink(plan.OutputLocation));

        return sb.ToString();
    }

    /// <summary>
    /// Short pipeline that only checks that the ATEM USB capture device opens and delivers frames.
    /// It runs next to the live stream, so a check never interrupts what viewers see.
    /// </summary>
    public static string BuildVideoProbe(EngineConfig c)
    {
        var device = string.IsNullOrWhiteSpace(c.VideoDeviceName) ? "" : $" device-name=\"{Escape(c.VideoDeviceName)}\"";
        return $"mfvideosrc{device} num-buffers=5 ! fakesink sync=false";
    }

    /// <summary>Short pipeline that only checks that the audio device opens and delivers samples.</summary>
    public static string BuildAudioProbe(EngineConfig c)
    {
        var device = string.IsNullOrWhiteSpace(c.AudioDeviceId) ? "" : $" device=\"{Escape(c.AudioDeviceId)}\"";
        return $"wasapi2src{device} num-buffers=10 ! fakesink sync=false";
    }

    private static string BuildAac(string element, int kbps) => element switch
    {
        // mfaacenc only accepts 96/128/160/192 kbit/s.
        "mfaacenc" => $"mfaacenc name={AudioEncoderName} bitrate={NearestMfAacBitrate(kbps) * 1000}",
        _ => $"{element} name={AudioEncoderName} bitrate={kbps * 1000}",
    };

    private static int NearestMfAacBitrate(int kbps)
    {
        int[] allowed = [96, 128, 160, 192];
        return allowed.MinBy(a => Math.Abs(a - kbps));
    }

    private static string BuildSink(string location)
    {
        if (location.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            var path = location["file:".Length..].TrimStart('/');
            if (OperatingSystem.IsWindows() is false) path = "/" + path;
            return $"filesink name=sink location=\"{Escape(path)}\" sync=false";
        }

        return $"rtmp2sink name=sink location=\"{Escape(location)}\" async-connect=true";
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
