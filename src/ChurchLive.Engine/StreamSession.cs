using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ChurchLive.Shared;
using Serilog;

namespace ChurchLive.Engine;

/// <summary>Snapshot of the stream, published to the UI every second.</summary>
internal sealed record SessionStatus(
    StreamState State,
    bool WantsStreaming,
    string? Encoder,
    string VideoSource,
    string AudioSource,
    string? Message,
    DateTimeOffset? LiveSince,
    int ReconnectAttempt,
    int BitrateKbps);

/// <summary>
/// Owns the GStreamer pipeline on a dedicated thread and keeps it running:
/// every error tears the pipeline down and rebuilds it with exponential back-off (2, 4, 8, 16, 30 s).
/// A missing ATEM feed or audio device falls back to a slate / silence so the stream itself never ends.
/// A stall watchdog restarts the pipeline when no bytes reach the output for 10 seconds.
/// </summary>
internal sealed unsafe class StreamSession : IDisposable
{
    private static readonly TimeSpan[] Backoff =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(16), TimeSpan.FromSeconds(30)];

    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(10);

    /// <summary>After this many consecutive failures of the ATEM feed we stream a slate and retry the real feed later.</summary>
    private const int VideoFailuresBeforeFallback = 2;

    /// <summary>
    /// While on slate / silence the real devices are checked with a separate probe pipeline, so the check itself
    /// never interrupts the stream. Only a successful probe restarts the pipeline. If the device then fails again
    /// (a flapping cable), the next checks wait longer: 15, 30, 60, 120, 240 s.
    /// </summary>
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(15);

    private const int MaxProbeBackoffSteps = 4;

    /// <summary>A real source that streamed this long counts as recovered, which resets the probe back-off.</summary>
    private static readonly TimeSpan StableRecovery = TimeSpan.FromMinutes(2);

    private readonly Func<EngineConfig> _configProvider;
    private readonly Func<StreamTargetConfig, string> _locationProvider;
    private readonly object _lock = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly HashSet<string> _brokenEncoders = new(StringComparer.Ordinal);

    private Thread? _thread;
    private volatile bool _wantsStreaming;
    private volatile bool _disposed;
    private SessionStatus _status = new(StreamState.Idle, false, null, "", "", null, null, 0, 0);

    // Byte counter fed by the native handoff callback (runs on a GStreamer streaming thread).
    private long _bytesOut;
    private GCHandle _selfHandle;

    private int _videoFailures;
    private int _audioFailures;
    private int _recoveries;
    private bool _lastRunWentLive;
    private bool _restartNow;

    // Shared memory for the UI's Program monitor; written from a GStreamer streaming thread.
    private PreviewFrameBuffer? _preview;
    private bool _previewBroken;

    private readonly string? _unavailableReason;

    /// <param name="unavailableReason">
    /// Set when GStreamer could not be loaded: the engine keeps running and reports the reason to the UI
    /// instead of exiting (an exiting engine would only be restarted over and over by the supervisor).
    /// </param>
    public StreamSession(Func<EngineConfig> configProvider, Func<StreamTargetConfig, string> locationProvider, string? unavailableReason = null)
    {
        _configProvider = configProvider;
        _locationProvider = locationProvider;
        _unavailableReason = unavailableReason;
        _selfHandle = GCHandle.Alloc(this);
        if (unavailableReason != null) _status = _status with { Message = unavailableReason };
    }

    public event Action<SessionStatus>? StatusChanged;

    public SessionStatus Status
    {
        get { lock (_lock) return _status; }
    }

    public bool WantsStreaming => _wantsStreaming;

    /// <summary>Idempotent: starting while already live does nothing.</summary>
    public void Start()
    {
        if (_unavailableReason != null)
        {
            Log.Warning("Stream start refused: {Reason}", _unavailableReason);
            Publish(st => st with { State = StreamState.Idle, Message = _unavailableReason });
            return;
        }

        _wantsStreaming = true;
        lock (_lock)
        {
            if (_thread is { IsAlive: true }) return;
            _brokenEncoders.Clear();
            _lastRunWentLive = false;
            _thread = new Thread(Run) { IsBackground = true, Name = "StreamSession" };
            _thread.Start();
        }
    }

    /// <summary>Idempotent: stopping while idle does nothing. Returns once the pipeline is torn down (max 10 s).</summary>
    public void Stop()
    {
        _wantsStreaming = false;
        _wake.Set();
        Thread? t;
        lock (_lock) t = _thread;
        t?.Join(TimeSpan.FromSeconds(10));
    }

    private void Run()
    {
        var attempt = 0;
        Publish(s => s with { State = StreamState.Starting, WantsStreaming = true, Message = null, ReconnectAttempt = 0 });

        while (_wantsStreaming && !_disposed)
        {
            string? failure;
            try
            {
                failure = RunOnce(ref attempt);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Pipeline attempt crashed");
                failure = ex.Message;
            }

            if (!_wantsStreaming || _disposed) break;

            if (_restartNow)
            {
                // Planned switch from slate / silence back to the real device: no back-off, no error state.
                _restartNow = false;
                Log.Information("{Reason}", failure);
                continue;
            }

            attempt++;
            var delay = Backoff[Math.Min(attempt - 1, Backoff.Length - 1)];
            Log.Warning("Stream interrupted ({Reason}); retry {Attempt} in {Delay}s", failure, attempt, delay.TotalSeconds);
            Publish(s => s with
            {
                State = StreamState.Reconnecting,
                Message = failure,
                LiveSince = null,
                ReconnectAttempt = attempt,
                BitrateKbps = 0,
            });
            _wake.WaitOne(delay);
        }

        Publish(s => s with
        {
            State = StreamState.Idle,
            WantsStreaming = false,
            LiveSince = null,
            ReconnectAttempt = 0,
            BitrateKbps = 0,
            Message = null,
        });
        Log.Information("Stream stopped");
    }

    /// <summary>Runs one pipeline until it fails or a stop is requested. Returns the failure reason, or null on a clean stop.</summary>
    private string? RunOnce(ref int attempt)
    {
        var config = _configProvider();

        // Before (re)opening the devices after a start or a failed attempt, check them quickly. A missing device
        // goes straight to slate / silence instead of costing several failed attempts with back-off.
        if (!_lastRunWentLive) ProbeSourcesBeforeStart(config);
        _lastRunWentLive = false;

        var plan = MakePlan(config);
        if (plan is null) return "No H.264 or AAC encoder is available (check the GStreamer installation).";

        var description = PipelineBuilder.Build(config, plan);
        Log.Information("Starting pipeline (encoder {Encoder}, video fallback {VF}, audio fallback {AF}): {Pipeline}",
            plan.Encoder.Element, plan.UseVideoFallback, plan.UseAudioFallback, Redact(description));

        IntPtr pipeline;
        try
        {
            pipeline = Gst.ParseLaunch(description);
        }
        catch (GstException ex)
        {
            // A parse error usually means an encoder property this GStreamer build does not know.
            _brokenEncoders.Add(plan.Encoder.Element);
            return $"Pipeline cannot be built: {ex.Message}";
        }

        var bus = Gst.GetBus(pipeline);
        var meter = Gst.GetByName(pipeline, PipelineBuilder.MeterName);
        Interlocked.Exchange(ref _bytesOut, 0);
        if (meter != IntPtr.Zero) Gst.ConnectHandoff(meter, &OnHandoff, GCHandle.ToIntPtr(_selfHandle));
        var previewTap = plan.WithPreview ? Gst.GetByName(pipeline, PipelineBuilder.PreviewTapName) : IntPtr.Zero;
        if (previewTap != IntPtr.Zero) Gst.ConnectHandoff(previewTap, &OnPreviewHandoff, GCHandle.ToIntPtr(_selfHandle));

        var isRetry = attempt > 0;
        Publish(s => s with
        {
            State = isRetry ? StreamState.Reconnecting : StreamState.Starting,
            Encoder = plan.Encoder.Label,
            VideoSource = plan.UseVideoFallback ? "Slate (ATEM unavailable)" : "ATEM USB",
            AudioSource = plan.UseAudioFallback ? "Silence (audio unavailable)" : "WASAPI",
        });

        string? failure = null;
        try
        {
            if (Gst.SetState(pipeline, Gst.State.Playing) == Gst.StateChangeReturn.Failure)
            {
                failure = "Pipeline failed to start.";
                ReadPendingError(bus, ref failure, plan);
                return failure;
            }

            var lastBytes = 0L;
            var lastProgress = Stopwatch.StartNew();
            var rateWindow = Stopwatch.StartNew();
            var bytesAtWindowStart = 0L;
            var isLive = false;
            var onFallback = plan.UseVideoFallback || plan.UseAudioFallback;
            var nextProbeAt = DateTime.UtcNow + CurrentProbeInterval();
            Task<(bool Video, bool Audio)>? probe = null;
            var realSourceLive = Stopwatch.StartNew();

            while (_wantsStreaming && !_disposed)
            {
                var msg = Gst.PopMessage(bus, TimeSpan.FromMilliseconds(250),
                    Gst.MessageType.Error | Gst.MessageType.Eos | Gst.MessageType.Warning | Gst.MessageType.StateChanged);

                if (msg != IntPtr.Zero)
                {
                    try
                    {
                        var type = Gst.GetMessageType(msg);
                        var src = Gst.GetMessageSource(msg);
                        if (type == Gst.MessageType.Error)
                        {
                            var srcName = Gst.GetObjectName(src);
                            var (text, debug) = Gst.ParseErrorOrWarning(msg, isWarning: false);
                            Log.Error("GStreamer error from {Source}: {Text} ({Debug})", srcName, text, debug);
                            failure = Classify(srcName, text, plan);
                            return failure;
                        }

                        if (type == Gst.MessageType.Eos)
                        {
                            return "Stream ended (EOS).";
                        }

                        if (type == Gst.MessageType.Warning)
                        {
                            var (text, debug) = Gst.ParseErrorOrWarning(msg, isWarning: true);
                            Log.Warning("GStreamer warning from {Source}: {Text} ({Debug})", Gst.GetObjectName(src), text, debug);
                        }
                        else if (type == Gst.MessageType.StateChanged && src == pipeline)
                        {
                            var (_, newState) = Gst.ParseStateChanged(msg);
                            if (newState == Gst.State.Playing && !isLive)
                            {
                                isLive = true;
                                OnLive(plan, ref attempt);
                            }
                        }
                    }
                    finally
                    {
                        Gst.UnrefMessage(msg);
                    }
                }

                // ---- watchdog + bitrate
                var bytes = Interlocked.Read(ref _bytesOut);
                if (bytes != lastBytes)
                {
                    lastBytes = bytes;
                    lastProgress.Restart();
                }
                else if (lastProgress.Elapsed > StallTimeout)
                {
                    if (isLive) return "No data reaches the output (stalled connection or source).";

                    // Nothing ever came out: most often the capture device opened but delivers no frames.
                    if (!plan.UseVideoFallback) _videoFailures++;
                    return "Stream did not start within 10 s.";
                }

                if (rateWindow.Elapsed >= TimeSpan.FromSeconds(1))
                {
                    var kbps = (int)((bytes - bytesAtWindowStart) * 8 / 1000 / rateWindow.Elapsed.TotalSeconds);
                    bytesAtWindowStart = bytes;
                    rateWindow.Restart();
                    Publish(s => s with { BitrateKbps = kbps });
                }

                if (!onFallback && isLive && _recoveries > 0 && realSourceLive.Elapsed > StableRecovery)
                {
                    _recoveries = 0;
                }

                // On slate / silence: check the real devices in the background; restart only once one works.
                if (onFallback && isLive)
                {
                    if (probe is null && DateTime.UtcNow >= nextProbeAt)
                    {
                        var probeVideo = plan.UseVideoFallback && Gst.HasElement("mfvideosrc");
                        var probeAudio = plan.UseAudioFallback && Gst.HasElement("wasapi2src");
                        probe = Task.Run(() => ProbeSources(config, probeVideo, probeAudio));
                    }
                    else if (probe is { IsCompleted: true })
                    {
                        var (videoOk, audioOk) = probe.Result;
                        probe = null;
                        nextProbeAt = DateTime.UtcNow + CurrentProbeInterval();
                        if (videoOk || audioOk)
                        {
                            if (videoOk) _videoFailures = 0;
                            if (audioOk) _audioFailures = 0;
                            _recoveries++;
                            _lastRunWentLive = true; // devices just proved to work: skip the start probe
                            _restartNow = true;
                            Log.Information("Real source is back (video {Video}, audio {Audio}); switching from fallback", videoOk, audioOk);
                            return videoOk ? "ATEM USB is back, switching to the real picture." : "Audio is back, switching to it.";
                        }
                    }
                }
            }

            return null;
        }
        finally
        {
            Gst.SetState(pipeline, Gst.State.Null);
            _preview?.Clear();
            Gst.Unref(previewTap);
            Gst.Unref(meter);
            Gst.Unref(bus);
            Gst.Unref(pipeline);
        }
    }

    private void OnLive(PipelinePlan plan, ref int attempt)
    {
        attempt = 0;
        _lastRunWentLive = true;
        if (!plan.UseVideoFallback) _videoFailures = 0;
        if (!plan.UseAudioFallback) _audioFailures = 0;
        Log.Information("Stream is live (encoder {Encoder})", plan.Encoder.Label);
        Publish(s => s with { State = StreamState.Live, LiveSince = DateTimeOffset.Now, Message = null, ReconnectAttempt = 0 });
    }

    private PipelinePlan? MakePlan(EngineConfig config)
    {
        VideoEncoder? encoder = null;
        if (!string.IsNullOrWhiteSpace(config.ForcedEncoder))
        {
            encoder = PipelineBuilder.VideoEncoders.FirstOrDefault(e => e.Element == config.ForcedEncoder);
            if (encoder is null) Log.Warning("Forced encoder {Encoder} is unknown, using automatic choice", config.ForcedEncoder);
        }

        encoder ??= PipelineBuilder.VideoEncoders.FirstOrDefault(e => !_brokenEncoders.Contains(e.Element) && Gst.HasElement(e.Element));
        if (encoder is null && _brokenEncoders.Count > 0)
        {
            // Every encoder failed once; forget the history and start over rather than give up.
            _brokenEncoders.Clear();
            encoder = PipelineBuilder.VideoEncoders.FirstOrDefault(e => Gst.HasElement(e.Element));
        }

        var aac = PipelineBuilder.AacEncoders.FirstOrDefault(Gst.HasElement);
        if (encoder is null || aac is null) return null;

        var useVideoFallback = _videoFailures >= VideoFailuresBeforeFallback || !Gst.HasElement("mfvideosrc");
        var useAudioFallback = _audioFailures >= VideoFailuresBeforeFallback || !Gst.HasElement("wasapi2src");

        var target = config.YouTube;
        return new PipelinePlan(encoder, aac, useVideoFallback, useAudioFallback, _locationProvider(target),
            WithPreview: config.ProgramPreview && !_previewBroken && EnsurePreviewBuffer());
    }

    private TimeSpan CurrentProbeInterval()
        => ProbeInterval * (1 << Math.Min(_recoveries, MaxProbeBackoffSteps));

    private void ProbeSourcesBeforeStart(EngineConfig config)
    {
        var probeVideo = _videoFailures < VideoFailuresBeforeFallback && Gst.HasElement("mfvideosrc");
        var probeAudio = _audioFailures < VideoFailuresBeforeFallback && Gst.HasElement("wasapi2src");
        if (!probeVideo && !probeAudio) return;

        var (videoOk, audioOk) = ProbeSources(config, probeVideo, probeAudio);
        if (probeVideo && !videoOk) _videoFailures = VideoFailuresBeforeFallback;
        if (probeAudio && !audioOk) _audioFailures = VideoFailuresBeforeFallback;
    }

    /// <summary>Checks video and audio in parallel; a source that is not probed reports false.</summary>
    private static (bool Video, bool Audio) ProbeSources(EngineConfig config, bool video, bool audio)
    {
        var videoTask = video
            ? Task.Run(() => SourceProbe.Run(PipelineBuilder.BuildVideoProbe(config), SourceProbe.DefaultTimeout))
            : Task.FromResult<string?>("not probed");
        var audioTask = audio
            ? Task.Run(() => SourceProbe.Run(PipelineBuilder.BuildAudioProbe(config), SourceProbe.DefaultTimeout))
            : Task.FromResult<string?>("not probed");
        Task.WaitAll(videoTask, audioTask);

        if (video) LogProbe("video", videoTask.Result);
        if (audio) LogProbe("audio", audioTask.Result);
        return (video && videoTask.Result is null, audio && audioTask.Result is null);
    }

    private static void LogProbe(string what, string? failure)
    {
        if (failure is null) Log.Information("Probe {What}: OK", what);
        else Log.Warning("Probe {What} failed: {Reason}", what, failure);
    }

    /// <summary>Decides which part failed so the next attempt can route around it.</summary>
    private string Classify(string sourceElement, string text, PipelinePlan plan)
    {
        if (sourceElement.StartsWith(PipelineBuilder.PreviewPrefix, StringComparison.Ordinal))
        {
            // The Program monitor is a convenience: drop it for this session rather than risk the stream again.
            _previewBroken = true;
            return $"Program preview failed and is turned off: {text}";
        }

        if (sourceElement.StartsWith(PipelineBuilder.VideoSourceName, StringComparison.Ordinal) || sourceElement.StartsWith("decodebin", StringComparison.Ordinal))
        {
            _videoFailures++;
            return $"ATEM USB video: {text}";
        }

        if (sourceElement.StartsWith(PipelineBuilder.AudioSourceName, StringComparison.Ordinal))
        {
            _audioFailures++;
            return $"Audio: {text}";
        }

        if (sourceElement.StartsWith(PipelineBuilder.VideoEncoderName, StringComparison.Ordinal))
        {
            _brokenEncoders.Add(plan.Encoder.Element);
            return $"Encoder {plan.Encoder.Label}: {text}";
        }

        if (sourceElement.StartsWith("sink", StringComparison.Ordinal))
        {
            return $"Server connection: {text}";
        }

        return text;
    }

    private void ReadPendingError(IntPtr bus, ref string failure, PipelinePlan plan)
    {
        var msg = Gst.PopMessage(bus, TimeSpan.FromMilliseconds(500), Gst.MessageType.Error);
        if (msg == IntPtr.Zero) return;
        try
        {
            var srcName = Gst.GetObjectName(Gst.GetMessageSource(msg));
            var (text, debug) = Gst.ParseErrorOrWarning(msg, isWarning: false);
            Log.Error("GStreamer error from {Source}: {Text} ({Debug})", srcName, text, debug);
            failure = Classify(srcName, text, plan);
        }
        finally
        {
            Gst.UnrefMessage(msg);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnHandoff(IntPtr identity, IntPtr buffer, IntPtr userData)
    {
        if (GCHandle.FromIntPtr(userData).Target is StreamSession session)
        {
            Interlocked.Add(ref session._bytesOut, (long)Gst.GetBufferSize(buffer));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnPreviewHandoff(IntPtr identity, IntPtr buffer, IntPtr userData)
    {
        try
        {
            if (GCHandle.FromIntPtr(userData).Target is StreamSession { _preview: { } preview })
            {
                Gst.ReadBuffer(buffer, preview, &WritePreview);
            }
        }
        catch
        {
            // Never let an exception cross into native code; a lost preview frame does not matter.
        }
    }

    private static void WritePreview(object state, byte* data, int length) => ((PreviewFrameBuffer)state).Write(data, length);

    private bool EnsurePreviewBuffer()
    {
        if (_preview != null) return true;
        try
        {
            _preview = PreviewFrameBuffer.CreateWriter();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Program preview shared memory unavailable; continuing without it");
            _previewBroken = true;
            return false;
        }
    }

    private void Publish(Func<SessionStatus, SessionStatus> update)
    {
        SessionStatus snapshot;
        lock (_lock)
        {
            _status = update(_status) with { WantsStreaming = _wantsStreaming };
            snapshot = _status;
        }

        try { StatusChanged?.Invoke(snapshot); }
        catch (Exception ex) { Log.Error(ex, "StatusChanged handler failed"); }
    }

    /// <summary>Hides the stream key in logs.</summary>
    private static string Redact(string pipeline)
    {
        const string marker = "rtmp2sink name=sink location=\"";
        var i = pipeline.IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return pipeline;
        var start = i + marker.Length;
        var end = pipeline.IndexOf('"', start);
        var url = pipeline[start..end];
        var lastSlash = url.LastIndexOf('/');
        return pipeline[..start] + url[..(lastSlash + 1)] + "***" + pipeline[end..];
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
        if (_selfHandle.IsAllocated) _selfHandle.Free();
        // _preview stays mapped until the process exits: a pipeline that did not stop in time may still write to it.
        _wake.Dispose();
    }
}
