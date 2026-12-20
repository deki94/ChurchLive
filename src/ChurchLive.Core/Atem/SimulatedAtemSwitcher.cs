namespace ChurchLive.Core.Atem;

/// <summary>Pretends to be an ATEM Mini Pro, so the app can be developed and tested without hardware.</summary>
public sealed class SimulatedAtemSwitcher : IAtemSwitcher
{
    private readonly object _lock = new();
    private long _program = 1;
    private long _preview = 2;
    private int _mixRateFrames = 30;
    private bool _inTransition;

    public bool IsConnected { get; private set; }
    public string ProductName => "ATEM Mini Pro (simulator)";

    public IReadOnlyList<AtemInput> Inputs { get; } =
    [
        new(1, "CAM1", "Camera 1", true),
        new(2, "CAM2", "Camera 2", true),
        new(3, "CAM3", "Camera 3", true),
        new(4, "CAM4", "Camera 4", true),
    ];

    public long ProgramInput { get { lock (_lock) return _program; } }
    public long PreviewInput { get { lock (_lock) return _preview; } }
    public bool InTransition { get { lock (_lock) return _inTransition; } }

    public event Action? StateChanged;
    public event Action? Disconnected;

    public async Task ConnectAsync(string address, CancellationToken ct)
    {
        await Task.Delay(300, ct);
        IsConnected = true;
        StateChanged?.Invoke();
    }

    public Task SetProgramAsync(long inputId)
    {
        lock (_lock) _program = inputId;
        StateChanged?.Invoke();
        return Task.CompletedTask;
    }

    public Task SetPreviewAsync(long inputId)
    {
        lock (_lock) _preview = inputId;
        StateChanged?.Invoke();
        return Task.CompletedTask;
    }

    public Task CutAsync()
    {
        lock (_lock) (_program, _preview) = (_preview, _program);
        StateChanged?.Invoke();
        return Task.CompletedTask;
    }

    public async Task AutoAsync()
    {
        int frames;
        lock (_lock)
        {
            if (_inTransition) return;
            _inTransition = true;
            frames = _mixRateFrames;
        }

        StateChanged?.Invoke();
        await Task.Delay(TimeSpan.FromSeconds(frames / 30.0));
        lock (_lock)
        {
            (_program, _preview) = (_preview, _program);
            _inTransition = false;
        }

        StateChanged?.Invoke();
    }

    public Task SetMixRateAsync(int frames)
    {
        lock (_lock) _mixRateFrames = Math.Max(1, frames);
        return Task.CompletedTask;
    }

    /// <summary>Test hook: simulates a network loss.</summary>
    public void SimulateDisconnect()
    {
        IsConnected = false;
        Disconnected?.Invoke();
    }

    public void Dispose() => IsConnected = false;
}
