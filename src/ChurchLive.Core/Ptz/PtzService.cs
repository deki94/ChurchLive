using ChurchLive.Shared;
using Serilog;

namespace ChurchLive.Core.Ptz;

/// <summary>
/// The PTZ cameras configured on the camera buttons (by button number 1-4). Rebuilt when the settings change;
/// a camera that disappears never affects switching or the stream.
/// </summary>
public sealed class PtzService : IAsyncDisposable
{
    private readonly object _gate = new();
    private Dictionary<int, IPtzCamera> _cameras = [];

    /// <summary>Raised when a camera's health or zoom changes, or the set of cameras changes. May fire on any thread.</summary>
    public event Action? Changed;

    public IPtzCamera? Get(int cameraNumber)
    {
        lock (_gate) return _cameras.GetValueOrDefault(cameraNumber);
    }

    public void Configure(ChurchLiveConfig config)
    {
        var next = new Dictionary<int, IPtzCamera>();
        var old = new List<IPtzCamera>();
        lock (_gate)
        {
            var interval = TimeSpan.FromMilliseconds(Math.Clamp(config.Ptz.MinCommandIntervalMs, 20, 2000));
            var poll = TimeSpan.FromSeconds(Math.Clamp(config.Ptz.PollIntervalSeconds, 1, 60));
            for (var i = 0; i < config.Cameras.Count && i < 4; i++)
            {
                var address = config.Cameras[i].PtzAddress.Trim();
                if (address.Length == 0) continue;
                var number = i + 1;

                // Keep a running camera when nothing about it changed (no reconnect, no lost commands).
                if (_cameras.TryGetValue(number, out var existing) && existing.Address == address &&
                    existing is SimulatedPtzCamera == config.Ptz.UseSimulator &&
                    (existing is not PanasonicPtzCamera p || (p.MinInterval == interval && p.PollInterval == poll)))
                {
                    next[number] = existing;
                    continue;
                }

                IPtzCamera camera = config.Ptz.UseSimulator
                    ? new SimulatedPtzCamera(address)
                    : new PanasonicPtzCamera(address, interval, poll);
                camera.Changed += OnCameraChanged;
                next[number] = camera;
                Log.Information("PTZ camera {Number} at {Address}{Sim}", number, address, config.Ptz.UseSimulator ? " (simulated)" : "");
            }

            old.AddRange(_cameras.Values.Where(c => !next.ContainsValue(c)));
            _cameras = next;
        }

        foreach (var camera in old)
        {
            camera.Changed -= OnCameraChanged;
            _ = camera.DisposeAsync().AsTask();
        }

        Changed?.Invoke();
    }

    private void OnCameraChanged() => Changed?.Invoke();

    public async ValueTask DisposeAsync()
    {
        List<IPtzCamera> cameras;
        lock (_gate)
        {
            cameras = _cameras.Values.ToList();
            _cameras = [];
        }

        // Leave no camera moving when the app closes: send stop, give it a moment to go out, then shut down.
        foreach (var camera in cameras) camera.Stop();
        if (cameras.Count > 0) await Task.Delay(400).ConfigureAwait(false);
        foreach (var camera in cameras) await camera.DisposeAsync().ConfigureAwait(false);
    }
}
