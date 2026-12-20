using ChurchLive.Shared;
using Serilog;

namespace ChurchLive.Core.Atem;

public enum AtemConnectionState { Disconnected, Connecting, Connected }

/// <summary>
/// Keeps a connection to the ATEM alive (reconnect every few seconds) and exposes a simple,
/// never-throwing command API to the UI. Commands while disconnected are logged and ignored:
/// the operator sees the red status, and the stream keeps running because video comes over USB.
/// </summary>
public sealed class AtemService : IAsyncDisposable
{
    private readonly Func<IAtemSwitcher> _factory;
    private readonly AtemConfig _config;
    private readonly CancellationTokenSource _cts = new();
    private IAtemSwitcher? _switcher;
    private Task? _loop;
    private readonly SemaphoreSlim _reconnectSignal = new(0);

    public AtemService(AtemConfig config, Func<IAtemSwitcher> factory)
    {
        _config = config;
        _factory = factory;
    }

    public AtemConnectionState ConnectionState { get; private set; } = AtemConnectionState.Disconnected;
    public string? LastError { get; private set; }
    public string ProductName => _switcher?.ProductName ?? "ATEM";
    public long ProgramInput => _switcher?.IsConnected == true ? _switcher.ProgramInput : 0;
    public long PreviewInput => _switcher?.IsConnected == true ? _switcher.PreviewInput : 0;
    public bool InTransition => _switcher?.IsConnected == true && _switcher.InTransition;
    public IReadOnlyList<AtemInput> Inputs => _switcher?.Inputs ?? [];

    /// <summary>Raised on any change (connection, program, preview). May fire on any thread.</summary>
    public event Action? Changed;

    public void Start() => _loop ??= Task.Run(() => ConnectionLoopAsync(_cts.Token));

    private volatile bool _reconnectRequested;

    /// <summary>Drops the current connection and connects again with the current config (address, simulator).</summary>
    public void Reconnect()
    {
        _reconnectRequested = true;
        _reconnectSignal.Release();
    }

    private async Task ConnectionLoopAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, _config.ReconnectIntervalSeconds));
        while (!ct.IsCancellationRequested)
        {
            if (_reconnectRequested || _switcher is not { IsConnected: true })
            {
                _reconnectRequested = false;
                await TryConnectAsync(ct).ConfigureAwait(false);
            }

            try
            {
                // Wake early when the switcher reports a disconnect.
                await _reconnectSignal.WaitAsync(interval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task TryConnectAsync(CancellationToken ct)
    {
        DisposeSwitcher();
        SetState(AtemConnectionState.Connecting);
        var switcher = _factory();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await switcher.ConnectAsync(_config.Address, timeout.Token).ConfigureAwait(false);

            switcher.StateChanged += OnSwitcherChanged;
            switcher.Disconnected += OnSwitcherDisconnected;
            _switcher = switcher;
            LastError = null;
            Log.Information("Connected to {Product} at {Address}", switcher.ProductName, _config.Address);
            SetState(AtemConnectionState.Connected);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            switcher.Dispose();
            if (LastError != ex.Message) Log.Warning("ATEM connect to {Address} failed: {Error}", _config.Address, ex.Message);
            LastError = ex.Message;
            SetState(AtemConnectionState.Disconnected);
        }
    }

    private void OnSwitcherChanged() => Changed?.Invoke();

    private void OnSwitcherDisconnected()
    {
        Log.Warning("ATEM disconnected");
        LastError = "Connection to the ATEM was lost";
        SetState(AtemConnectionState.Disconnected);
        _reconnectSignal.Release();
    }

    private void SetState(AtemConnectionState state)
    {
        ConnectionState = state;
        Changed?.Invoke();
    }

    public Task SetPreviewAsync(long inputId) => RunAsync("preview " + inputId, s => s.SetPreviewAsync(inputId));
    public Task SetProgramAsync(long inputId) => RunAsync("program " + inputId, s => s.SetProgramAsync(inputId));
    public Task CutAsync() => RunAsync("cut", s => s.CutAsync());
    public Task AutoAsync() => RunAsync("auto", s => s.AutoAsync());
    public Task SetMixRateAsync(int frames) => RunAsync("mix rate " + frames, s => s.SetMixRateAsync(frames));

    private async Task RunAsync(string what, Func<IAtemSwitcher, Task> action)
    {
        var s = _switcher;
        if (s is not { IsConnected: true })
        {
            Log.Warning("ATEM command {Command} ignored: not connected", what);
            return;
        }

        try
        {
            await action(s).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "ATEM command {Command} failed", what);
        }
    }

    private void DisposeSwitcher()
    {
        var s = _switcher;
        _switcher = null;
        if (s == null) return;
        s.StateChanged -= OnSwitcherChanged;
        s.Disconnected -= OnSwitcherDisconnected;
        try { s.Dispose(); } catch (Exception ex) { Log.Debug(ex, "Switcher dispose failed"); }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_loop != null) { try { await _loop.ConfigureAwait(false); } catch { /* shutting down */ } }
        DisposeSwitcher();
        _cts.Dispose();
    }
}
