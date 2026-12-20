using Serilog;

namespace ChurchLive.Core.Ptz;

/// <summary>PTZ camera stand-in for testing without hardware: always online, zoom position follows the commands.</summary>
public sealed class SimulatedPtzCamera : IPtzCamera
{
    private readonly Timer _timer;
    private double _zoomSpeed;
    private double _zoom = 0.35;

    public SimulatedPtzCamera(string address)
    {
        Address = address;
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));
    }

    public string Address { get; }
    public PtzHealth Health => PtzHealth.Online;
    public double? ZoomPosition => _zoom;
    public event Action? Changed;

    public void Move(double pan, double tilt) => Log.Debug("PTZ sim {Address}: move {Pan:0.00} {Tilt:0.00}", Address, pan, tilt);

    public void ZoomSpeed(double speed) => _zoomSpeed = speed;

    public void ZoomTo(double position)
    {
        _zoom = Math.Clamp(position, 0, 1);
        Changed?.Invoke();
    }

    public void Stop() => _zoomSpeed = 0;

    public void RecallPreset(int preset) => Log.Information("PTZ sim {Address}: recall preset {Preset}", Address, preset);

    public void StorePreset(int preset) => Log.Information("PTZ sim {Address}: store preset {Preset}", Address, preset);

    private void Tick()
    {
        if (_zoomSpeed == 0) return;
        _zoom = Math.Clamp(_zoom + _zoomSpeed * 0.03, 0, 1);
        Changed?.Invoke();
    }

    public ValueTask DisposeAsync() => _timer.DisposeAsync();
}
