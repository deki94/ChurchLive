namespace ChurchLive.Core.Ptz;

public enum PtzHealth { Unknown, Online, Standby, Offline }

/// <summary>
/// One PTZ camera. All methods are non-blocking and never throw: commands are queued and sent in the background,
/// problems show up in <see cref="Health"/> and the log. Continuous moves use speeds in -1..1 (0 = stop).
/// </summary>
public interface IPtzCamera : IAsyncDisposable
{
    string Address { get; }
    PtzHealth Health { get; }

    /// <summary>Zoom position 0 (wide) .. 1 (tele), or null when unknown.</summary>
    double? ZoomPosition { get; }

    /// <summary>pan: -1 left .. 1 right; tilt: -1 down .. 1 up.</summary>
    void Move(double pan, double tilt);

    /// <summary>-1 wide .. 1 tele.</summary>
    void ZoomSpeed(double speed);

    /// <summary>Absolute zoom position 0 (wide) .. 1 (tele).</summary>
    void ZoomTo(double position);

    /// <summary>Stops pan, tilt and zoom.</summary>
    void Stop();

    /// <summary>Preset 1..100.</summary>
    void RecallPreset(int preset);

    void StorePreset(int preset);

    /// <summary>Raised when <see cref="Health"/> or <see cref="ZoomPosition"/> changes. May fire on any thread.</summary>
    event Action? Changed;
}
