using System.Diagnostics;
using System.Globalization;
using Serilog;

namespace ChurchLive.Core.Ptz;

/// <summary>
/// Panasonic AW-series PTZ camera (AW-UE70, AW-HE/UE family) over the HTTP "aw_ptz" CGI:
/// <c>http://IP/cgi-bin/aw_ptz?cmd=%23PTS5050&amp;res=1</c>.
///
/// One background sender per camera keeps at least <c>minInterval</c> between commands (the camera drops or rejects
/// commands that come too fast). Continuous moves are "latest wins" slots, so a joystick never builds a backlog;
/// presets are queued in order. Stop overwrites the move slots, so it is always the next thing sent.
/// </summary>
public sealed class PanasonicPtzCamera : IPtzCamera
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(1.5);

    // Absolute zoom range of the aw_ptz protocol (#AXZ / #GZ), in hex: 555h = wide end, FFFh = tele end.
    private const int ZoomMin = 0x555;
    private const int ZoomMax = 0xFFF;

    private readonly TimeSpan _minInterval;
    private readonly TimeSpan _pollInterval;
    private readonly object _gate = new();
    private readonly Queue<string> _ordered = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    private string? _moveSlot;
    private string? _zoomSlot;
    private string? _lastMoveSent = "#PTS5050";
    private string? _lastZoomSent = "#Z50";
    private int _failures;

    public PanasonicPtzCamera(string address, TimeSpan minInterval, TimeSpan pollInterval)
    {
        Address = address;
        _minInterval = minInterval;
        _pollInterval = pollInterval;
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    public string Address { get; }
    public TimeSpan MinInterval => _minInterval;
    public TimeSpan PollInterval => _pollInterval;
    public PtzHealth Health { get; private set; } = PtzHealth.Unknown;
    public double? ZoomPosition { get; private set; }
    public event Action? Changed;

    public void Move(double pan, double tilt)
        => SetSlot(ref _moveSlot, $"#PTS{SpeedCode(pan):00}{SpeedCode(tilt):00}");

    public void ZoomSpeed(double speed) => SetSlot(ref _zoomSlot, $"#Z{SpeedCode(speed):00}");

    public void ZoomTo(double position)
    {
        var value = ZoomMin + (int)Math.Round(Math.Clamp(position, 0, 1) * (ZoomMax - ZoomMin));
        SetSlot(ref _zoomSlot, "#AXZ" + value.ToString("X3", CultureInfo.InvariantCulture));
    }

    public void Stop()
    {
        lock (_gate)
        {
            _moveSlot = "#PTS5050";
            _zoomSlot = "#Z50";
        }

        _wake.Release();
    }

    public void RecallPreset(int preset) => Enqueue($"#R{PresetIndex(preset):00}");

    public void StorePreset(int preset) => Enqueue($"#M{PresetIndex(preset):00}");

    /// <summary>
    /// Maps -1..1 to the protocol's speed byte: 50 = stop, 49..01 one way, 51..99 the other. A small dead zone stops
    /// joystick drift; the curve gives fine control near the centre and full speed at the edge.
    /// </summary>
    public static int SpeedCode(double value)
    {
        value = Math.Clamp(value, -1, 1);
        var magnitude = Math.Abs(value);
        if (magnitude < 0.04) return 50;
        var step = 1 + (int)Math.Round(Math.Pow((magnitude - 0.04) / 0.96, 1.6) * 48);
        return value > 0 ? 50 + step : 50 - step;
    }

    private static int PresetIndex(int preset) => Math.Clamp(preset, 1, 100) - 1;

    private void SetSlot(ref string? slot, string command)
    {
        lock (_gate) slot = command;
        _wake.Release();
    }

    private void Enqueue(string command)
    {
        lock (_gate) _ordered.Enqueue(command);
        _wake.Release();
    }

    private string? TakeNext()
    {
        lock (_gate)
        {
            // A stop always goes first: it is the command whose delay the operator notices (and fears) most.
            if (_moveSlot == "#PTS5050")
            {
                _moveSlot = null;
                if (_lastMoveSent != "#PTS5050") return _lastMoveSent = "#PTS5050";
            }

            if (_ordered.Count > 0) return _ordered.Dequeue();

            // Skip a slot that repeats what the camera is already doing (the joystick sends the same speed often).
            if (_moveSlot is not null)
            {
                var move = _moveSlot;
                _moveSlot = null;
                if (move != _lastMoveSent) return _lastMoveSent = move;
            }

            if (_zoomSlot is not null)
            {
                var zoom = _zoomSlot;
                _zoomSlot = null;
                if (zoom != _lastZoomSent || zoom.StartsWith("#AXZ", StringComparison.Ordinal)) return _lastZoomSent = zoom;
            }

            return null;
        }
    }

    /// <summary>
    /// A move or zoom command that did not reach the camera is put back (unless a newer one is waiting), so a lost
    /// "stop" is repeated until the camera gets it instead of leaving the camera moving.
    /// </summary>
    private void RetryLater(string command)
    {
        lock (_gate)
        {
            if (command.StartsWith("#PTS", StringComparison.Ordinal))
            {
                _lastMoveSent = null;
                _moveSlot ??= command;
            }
            else if (command.StartsWith("#Z", StringComparison.Ordinal))
            {
                _lastZoomSent = null;
                _zoomSlot ??= command;
            }
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var sinceLast = Stopwatch.StartNew();
        var sincePoll = Stopwatch.StartNew();
        await PollAsync(ct).ConfigureAwait(false);
        sincePoll.Restart();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var command = TakeNext();
                if (command is null)
                {
                    var untilPoll = _pollInterval - sincePoll.Elapsed;
                    if (untilPoll <= TimeSpan.Zero)
                    {
                        // A poll is a command too: keep the distance to the one sent just before it.
                        var pollWait = _minInterval - sinceLast.Elapsed;
                        if (pollWait > TimeSpan.Zero) await Task.Delay(pollWait, ct).ConfigureAwait(false);
                        await PollAsync(ct).ConfigureAwait(false);
                        sincePoll.Restart();
                        sinceLast.Restart();
                        continue;
                    }

                    await _wake.WaitAsync(untilPoll, ct).ConfigureAwait(false);
                    continue;
                }

                var wait = _minInterval - sinceLast.Elapsed;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
                var reply = await SendAsync(command, ct).ConfigureAwait(false);
                sinceLast.Restart();
                if (reply is null) RetryLater(command);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "PTZ {Address}: sender loop error", Address);
                await Task.Delay(500, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        var power = await SendAsync("#O", ct).ConfigureAwait(false);
        if (power is null) return;
        if (power.StartsWith('p'))
        {
            SetHealth(power == "p1" ? PtzHealth.Online : PtzHealth.Standby);
        }

        await Task.Delay(_minInterval, ct).ConfigureAwait(false);
        var zoom = await SendAsync("#GZ", ct).ConfigureAwait(false);
        if (zoom is { Length: 5 } && zoom.StartsWith("gz", StringComparison.Ordinal) &&
            int.TryParse(zoom.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var raw))
        {
            var position = Math.Clamp((raw - ZoomMin) / (double)(ZoomMax - ZoomMin), 0, 1);
            if (ZoomPosition is null || Math.Abs(ZoomPosition.Value - position) > 0.005)
            {
                ZoomPosition = position;
                Changed?.Invoke();
            }
        }
    }

    /// <summary>Sends one command; returns the camera's reply, or null when the camera could not be reached.</summary>
    private async Task<string?> SendAsync(string command, CancellationToken ct)
    {
        var url = $"http://{Address}/cgi-bin/aw_ptz?cmd={Uri.EscapeDataString(command)}&res=1";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var response = await Http.GetAsync(url, timeout.Token).ConfigureAwait(false);
            var body = (await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false)).Trim();
            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("PTZ {Address}: {Command} -> HTTP {Status}", Address, command, (int)response.StatusCode);
                return null;
            }

            if (body.StartsWith("eR", StringComparison.Ordinal) || body.StartsWith("er", StringComparison.Ordinal))
            {
                // eR1 = unsupported, eR2 = busy, eR3 = out of range.
                Log.Warning("PTZ {Address}: {Command} -> {Reply}", Address, command, body);
            }

            _failures = 0;
            if (Health is PtzHealth.Offline or PtzHealth.Unknown && !command.StartsWith("#O", StringComparison.Ordinal))
            {
                SetHealth(PtzHealth.Online);
            }

            return body;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _failures++;
            if (_failures == 2) Log.Warning("PTZ {Address} unreachable: {Error}", Address, ex.Message);
            if (_failures >= 2) SetHealth(PtzHealth.Offline);
            return null;
        }
    }

    private void SetHealth(PtzHealth health)
    {
        if (Health == health) return;
        Health = health;
        if (health == PtzHealth.Offline) ZoomPosition = null;
        // After a reconnect the camera may be moving from an old command: make the next stop/move go out.
        if (health == PtzHealth.Online) lock (_gate) { _lastMoveSent = null; _lastZoomSent = null; }
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        try { await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
        _cts.Dispose();
    }
}
