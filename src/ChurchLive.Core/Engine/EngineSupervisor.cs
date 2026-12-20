using System.Diagnostics;
using System.IO.Pipes;
using ChurchLive.Shared;
using Serilog;

namespace ChurchLive.Core.Engine;

public enum EngineLink { Starting, Connected, Restarting }

/// <summary>
/// Starts the engine process (or attaches to one that is already running, e.g. after the UI was restarted),
/// talks to it over the named pipe and restarts it when it crashes or stops sending heartbeats for 5 seconds.
/// The engine keeps running when the UI closes, so closing the window never stops a live stream.
/// </summary>
public sealed class EngineSupervisor : IAsyncDisposable
{
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(5);

    private readonly string _enginePath;
    private readonly CancellationTokenSource _cts = new();
    private JsonLineChannel? _channel;
    private Task? _loop;
    private DateTime _lastHeartbeat = DateTime.UtcNow;

    public EngineSupervisor(string enginePath) => _enginePath = enginePath;

    public EngineLink Link { get; private set; } = EngineLink.Starting;

    /// <summary>Latest status reported by the engine (null until the first heartbeat).</summary>
    public IpcMessage? Status { get; private set; }

    /// <summary>Raised whenever <see cref="Status"/> or <see cref="Link"/> changes. May fire on any thread.</summary>
    public event Action? Changed;

    public void Start() => _loop ??= Task.Run(() => SuperviseAsync(_cts.Token));

    public Task StartStreamAsync() => SendAsync(new IpcMessage { Type = IpcMessage.StreamStart });

    public Task StopStreamAsync() => SendAsync(new IpcMessage { Type = IpcMessage.StreamStop });

    /// <summary>Asks the engine to probe capture devices; the answer arrives in <see cref="DevicesChanged"/>.</summary>
    public Task RequestDevicesAsync() => SendAsync(new IpcMessage { Type = IpcMessage.DevicesList });

    public IReadOnlyList<CaptureDevice> VideoDevices { get; private set; } = [];
    public IReadOnlyList<CaptureDevice> AudioDevices { get; private set; } = [];

    /// <summary>Raised when a device list arrives. May fire on any thread.</summary>
    public event Action? DevicesChanged;

    private async Task SendAsync(IpcMessage msg)
    {
        var channel = _channel;
        if (channel is null)
        {
            Log.Warning("Engine command {Type} dropped: engine not connected", msg.Type);
            return;
        }

        try
        {
            await channel.WriteAsync(msg, _cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Engine command {Type} failed", msg.Type);
        }
    }

    private async Task SuperviseAsync(CancellationToken ct)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var pipe = new NamedPipeClientStream(".", IpcNames.EnginePipe, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    // Attach to an engine that is already running (UI restart), otherwise launch one.
                    await pipe.ConnectAsync(1000, ct).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    LaunchEngine();
                    pipe = new NamedPipeClientStream(".", IpcNames.EnginePipe, PipeDirection.InOut, PipeOptions.Asynchronous);
                    await pipe.ConnectAsync(10_000, ct).ConfigureAwait(false);
                }

                await using var channel = new JsonLineChannel(pipe);
                _channel = channel;
                _lastHeartbeat = DateTime.UtcNow;
                failures = 0;
                SetLink(EngineLink.Connected);
                Log.Information("Connected to engine");

                await ReadUntilLostAsync(channel, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Engine link failed");
            }
            finally
            {
                _channel = null;
            }

            if (ct.IsCancellationRequested) break;
            failures++;
            SetLink(EngineLink.Restarting);
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(failures, 5)), ct).ConfigureAwait(false);
        }
    }

    private async Task ReadUntilLostAsync(JsonLineChannel channel, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watchdog = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(linked.Token).ConfigureAwait(false))
            {
                if (DateTime.UtcNow - _lastHeartbeat > HeartbeatTimeout)
                {
                    Log.Error("Engine heartbeat lost for {Seconds}s, killing and restarting it", HeartbeatTimeout.TotalSeconds);
                    KillEngine();
                    await linked.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }, linked.Token);

        try
        {
            while (!linked.IsCancellationRequested)
            {
                var msg = await channel.ReadAsync(linked.Token).ConfigureAwait(false);
                if (msg is null) break; // engine closed the pipe (crash or exit)
                if (msg.Type == IpcMessage.Devices)
                {
                    VideoDevices = msg.VideoDevices ?? [];
                    AudioDevices = msg.AudioDevices ?? [];
                    DevicesChanged?.Invoke();
                    continue;
                }

                if (msg.Type != IpcMessage.Status) continue;
                _lastHeartbeat = DateTime.UtcNow;
                Status = msg;
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // watchdog fired
        }
        finally
        {
            await linked.CancelAsync().ConfigureAwait(false);
            try { await watchdog.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }

    private void LaunchEngine()
    {
        if (!File.Exists(_enginePath))
        {
            throw new FileNotFoundException("Engine executable not found", _enginePath);
        }

        Log.Information("Launching engine {Path}", _enginePath);
        var psi = new ProcessStartInfo(_enginePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(_enginePath)!,
        };
        // Not tied to our lifetime on purpose: the stream must survive a UI crash.
        Process.Start(psi);
    }

    private static void KillEngine()
    {
        foreach (var p in Process.GetProcessesByName("ChurchLive.Engine"))
        {
            try { p.Kill(entireProcessTree: true); }
            catch (Exception ex) { Log.Warning(ex, "Could not kill engine {Pid}", p.Id); }
            finally { p.Dispose(); }
        }
    }

    private void SetLink(EngineLink link)
    {
        Link = link;
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_loop != null) { try { await _loop.ConfigureAwait(false); } catch { /* shutting down */ } }
        _cts.Dispose();
    }
}
