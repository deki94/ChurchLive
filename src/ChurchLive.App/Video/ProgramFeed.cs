using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ChurchLive.Shared;

namespace ChurchLive.App.Video;

/// <summary>
/// Shows the picture the engine is sending (a 640x360 copy the engine puts into shared memory).
/// A worker thread copies new frames out of shared memory; the UI thread only copies them into a bitmap.
/// Two bitmaps take turns, so the one on screen is never written while it is drawn.
/// </summary>
public sealed class ProgramFeed : IDisposable
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(1);

    private readonly Action<Bitmap?> _show;
    private readonly Timer _timer;
    private readonly byte[] _frame = new byte[PreviewFrameBuffer.FrameBytes];
    private readonly WriteableBitmap[] _bitmaps = new WriteableBitmap[2];
    private readonly object _gate = new();
    private PreviewFrameBuffer? _buffer;
    private long _sequence;
    private int _next;
    private int _presentPending;
    private bool _showing;
    private DateTime _nextOpenAttempt;
    private volatile bool _disposed;

    /// <param name="show">Called on the UI thread with each new picture, and with null when the engine stops sending.</param>
    public ProgramFeed(Action<Bitmap?> show)
    {
        _show = show;
        _timer = new Timer(_ => Poll(), null, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(100));
    }

    private void Poll()
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_buffer is null)
            {
                if (DateTime.UtcNow < _nextOpenAttempt) return;
                _buffer = PreviewFrameBuffer.TryOpenReader();
                if (_buffer is null)
                {
                    _nextOpenAttempt = DateTime.UtcNow.AddSeconds(2);
                    return;
                }
            }

            if (Volatile.Read(ref _presentPending) == 1) return; // UI still busy with the last frame
            if (_buffer.TryRead(_frame, ref _sequence, MaxAge))
            {
                Interlocked.Exchange(ref _presentPending, 1);
                Dispatcher.UIThread.Post(Present, DispatcherPriority.Background);
            }
            else if (_showing && !_buffer.HasRecentFrame(MaxAge))
            {
                Dispatcher.UIThread.Post(Hide);
            }
        }
    }

    private void Present()
    {
        try
        {
            if (_disposed) return;
            var bitmap = _bitmaps[_next] ??= new WriteableBitmap(
                new PixelSize(PreviewFrameBuffer.Width, PreviewFrameBuffer.Height), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using (var locked = bitmap.Lock())
            {
                lock (_gate)
                {
                    for (var y = 0; y < PreviewFrameBuffer.Height; y++)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(_frame, y * PreviewFrameBuffer.Stride,
                            locked.Address + y * locked.RowBytes, PreviewFrameBuffer.Stride);
                    }
                }
            }

            _next ^= 1;
            _showing = true;
            _show(bitmap);
        }
        finally
        {
            Interlocked.Exchange(ref _presentPending, 0);
        }
    }

    private void Hide()
    {
        if (!_showing || _disposed) return;
        _showing = false;
        _show(null);
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        lock (_gate)
        {
            _buffer?.Dispose();
            _buffer = null;
        }
    }
}
