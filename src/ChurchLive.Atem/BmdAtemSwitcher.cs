using System.Runtime.InteropServices;
using System.Windows.Threading;
using BMDSwitcherAPI;
using ChurchLive.Core.Atem;
using Serilog;

namespace ChurchLive.Atem;

/// <summary>
/// <see cref="IAtemSwitcher"/> on top of the Blackmagic ATEM Switchers SDK.
/// All COM objects are created and used on one dedicated STA thread with a message pump (a WPF
/// Dispatcher), so the SDK never sees calls from the UI thread or the thread pool.
/// SDK callbacks may arrive on other threads; they only post work to that STA thread.
/// </summary>
public sealed class BmdAtemSwitcher : IAtemSwitcher
{
    private readonly Thread _thread;
    private readonly Dispatcher _dispatcher;

    // COM state, touched only on the STA thread.
    private IBMDSwitcher? _switcher;
    private IBMDSwitcherMixEffectBlock? _me;
    private SwitcherCallback? _switcherCallback;
    private MixEffectCallback? _meCallback;

    // Cached state, readable from any thread.
    private volatile bool _connected;
    private long _program;
    private long _preview;
    private volatile bool _inTransition;
    private IReadOnlyList<AtemInput> _inputs = [];
    private string _productName = "ATEM";

    public BmdAtemSwitcher()
    {
        using var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        _thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "ATEM SDK (STA)",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
        _dispatcher = dispatcher!;
    }

    public bool IsConnected => _connected;
    public string ProductName => _productName;
    public IReadOnlyList<AtemInput> Inputs => _inputs;
    public long ProgramInput => Interlocked.Read(ref _program);
    public long PreviewInput => Interlocked.Read(ref _preview);
    public bool InTransition => _inTransition;

    public event Action? StateChanged;
    public event Action? Disconnected;

    public async Task ConnectAsync(string address, CancellationToken ct)
    {
        // ConnectTo blocks for up to several seconds and cannot be cancelled; we stop waiting instead.
        var connect = _dispatcher.InvokeAsync(() => ConnectOnSta(address)).Task;
        await connect.WaitAsync(ct).ConfigureAwait(false);
    }

    private void ConnectOnSta(string address)
    {
        var discovery = new CBMDSwitcherDiscovery();
        _BMDSwitcherConnectToFailure failure = 0;
        IBMDSwitcher switcher;
        try
        {
            discovery.ConnectTo(address, out switcher, out failure);
        }
        catch (COMException ex)
        {
            throw new AtemConnectException(DescribeFailure(failure), ex);
        }
        finally
        {
            Marshal.ReleaseComObject(discovery);
        }

        _switcher = switcher;
        switcher.GetProductName(out var productName);
        _productName = productName;

        _inputs = ReadInputs(switcher);
        _me = FirstMixEffectBlock(switcher) ?? throw new AtemConnectException("The ATEM has no mix effect block.");

        // Make AUTO a mix (dissolve); the duration is set by SetMixRateAsync.
        if (_me is IBMDSwitcherTransitionParameters transition)
        {
            transition.SetNextTransitionStyle(_BMDSwitcherTransitionStyle.bmdSwitcherTransitionStyleMix);
        }

        _switcherCallback = new SwitcherCallback(this);
        switcher.AddCallback(_switcherCallback);
        _meCallback = new MixEffectCallback(this);
        _me.AddCallback(_meCallback);

        RefreshMixEffectState();
        _connected = true;
        StateChanged?.Invoke();
    }

    private static IReadOnlyList<AtemInput> ReadInputs(IBMDSwitcher switcher)
    {
        var result = new List<AtemInput>();
        var iid = typeof(IBMDSwitcherInputIterator).GUID;
        switcher.CreateIterator(ref iid, out var ptr);
        var iterator = (IBMDSwitcherInputIterator)Marshal.GetObjectForIUnknown(ptr);
        Marshal.Release(ptr);
        try
        {
            iterator.Next(out var input);
            while (input != null)
            {
                input.GetInputId(out long id);
                input.GetShortName(out string shortName);
                input.GetLongName(out string longName);
                input.GetPortType(out _BMDSwitcherPortType portType);
                result.Add(new AtemInput(id, shortName, longName, portType == _BMDSwitcherPortType.bmdSwitcherPortTypeExternal));
                Marshal.ReleaseComObject(input);
                iterator.Next(out input);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(iterator);
        }

        return result;
    }

    private static IBMDSwitcherMixEffectBlock? FirstMixEffectBlock(IBMDSwitcher switcher)
    {
        var iid = typeof(IBMDSwitcherMixEffectBlockIterator).GUID;
        switcher.CreateIterator(ref iid, out var ptr);
        var iterator = (IBMDSwitcherMixEffectBlockIterator)Marshal.GetObjectForIUnknown(ptr);
        Marshal.Release(ptr);
        try
        {
            iterator.Next(out var me);
            return me;
        }
        finally
        {
            Marshal.ReleaseComObject(iterator);
        }
    }

    private void RefreshMixEffectState()
    {
        if (_me == null) return;
        _me.GetProgramInput(out long program);
        _me.GetPreviewInput(out long preview);
        _me.GetInTransition(out int inTransition);
        Interlocked.Exchange(ref _program, program);
        Interlocked.Exchange(ref _preview, preview);
        _inTransition = inTransition != 0;
    }

    public Task SetProgramAsync(long inputId) => OnSta(() => _me?.SetProgramInput(inputId));
    public Task SetPreviewAsync(long inputId) => OnSta(() => _me?.SetPreviewInput(inputId));
    public Task CutAsync() => OnSta(() => _me?.PerformCut());
    public Task AutoAsync() => OnSta(() => _me?.PerformAutoTransition());

    public Task SetMixRateAsync(int frames) => OnSta(() =>
    {
        if (_me is IBMDSwitcherTransitionMixParameters mix) mix.SetRate((uint)Math.Clamp(frames, 1, 250));
    });

    private Task OnSta(Action action) => _dispatcher.InvokeAsync(() =>
    {
        if (!_connected) throw new InvalidOperationException("ATEM is not connected");
        action();
    }).Task;

    // ---------------------------------------------------------------- SDK callbacks (any thread)

    private void OnMixEffectEvent(_BMDSwitcherMixEffectBlockEventType eventType)
    {
        switch (eventType)
        {
            case _BMDSwitcherMixEffectBlockEventType.bmdSwitcherMixEffectBlockEventTypeProgramInputChanged:
            case _BMDSwitcherMixEffectBlockEventType.bmdSwitcherMixEffectBlockEventTypePreviewInputChanged:
            case _BMDSwitcherMixEffectBlockEventType.bmdSwitcherMixEffectBlockEventTypeInTransitionChanged:
                _dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        RefreshMixEffectState();
                        StateChanged?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Reading ATEM state failed");
                    }
                });
                break;
        }
    }

    private void OnSwitcherEvent(_BMDSwitcherEventType eventType)
    {
        if (eventType != _BMDSwitcherEventType.bmdSwitcherEventTypeDisconnected) return;
        _connected = false;
        Disconnected?.Invoke();
    }

    private static string DescribeFailure(_BMDSwitcherConnectToFailure failure) => failure switch
    {
        _BMDSwitcherConnectToFailure.bmdSwitcherConnectToFailureNoResponse => "The ATEM does not respond (check its IP address and the network).",
        _BMDSwitcherConnectToFailure.bmdSwitcherConnectToFailureIncompatibleFirmware => "The ATEM firmware does not match the installed ATEM Software Control.",
        _ => $"Connecting to the ATEM failed ({failure}).",
    };

    public void Dispose()
    {
        _connected = false;
        try
        {
            _dispatcher.Invoke(() =>
            {
                try
                {
                    if (_me != null && _meCallback != null) _me.RemoveCallback(_meCallback);
                    if (_switcher != null && _switcherCallback != null) _switcher.RemoveCallback(_switcherCallback);
                }
                catch (COMException) { /* switcher already gone */ }

                if (_me != null) Marshal.ReleaseComObject(_me);
                if (_switcher != null) Marshal.ReleaseComObject(_switcher);
                _me = null;
                _switcher = null;
            }, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "ATEM dispose failed");
        }
        finally
        {
            _dispatcher.InvokeShutdown();
        }
    }

    private sealed class SwitcherCallback(BmdAtemSwitcher owner) : IBMDSwitcherCallback
    {
        public void Notify(_BMDSwitcherEventType eventType, _BMDSwitcherVideoMode coreVideoMode) => owner.OnSwitcherEvent(eventType);
    }

    private sealed class MixEffectCallback(BmdAtemSwitcher owner) : IBMDSwitcherMixEffectBlockCallback
    {
        public void Notify(_BMDSwitcherMixEffectBlockEventType eventType) => owner.OnMixEffectEvent(eventType);
    }
}
