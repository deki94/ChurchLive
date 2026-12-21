using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ChurchLive.Core.Video;
using Serilog;

namespace ChurchLive.App.Video;

/// <summary>
/// Live picture of one camera for the camera tile and the Preview monitor. Receives MJPEG over the network, decodes
/// on a worker thread (dropping frames while a decode is still running) and hands bitmaps to the UI thread.
/// Purely for the operator: the stream never depends on it.
/// </summary>
public sealed class CameraFeed : IAsyncDisposable
{
    private const int DecodeWidth = 640;

    private readonly MjpegReader _reader;
    private readonly Action<Bitmap?> _show;
    private readonly Action<bool> _connection;
    private int _decoding;
    private volatile bool _disposed;

    // The bitmap on screen and the one before it: the renderer may still draw the previous one for a frame,
    // so a bitmap is disposed only once two newer ones replaced it.
    private Bitmap? _current;
    private Bitmap? _previous;

    /// <param name="show">Called on the UI thread with each new picture (null when the feed stops).</param>
    /// <param name="connection">Called on the UI thread when pictures start or stop arriving.</param>
    public CameraFeed(string url, int maxFps, Action<Bitmap?> show, Action<bool> connection)
    {
        Url = url;
        _show = show;
        _connection = connection;
        _reader = new MjpegReader(url, maxFps);
        _reader.Frame += OnFrame;
        _reader.ConnectionChanged += OnConnectionChanged;
    }

    public string Url { get; }

    private void OnFrame(byte[] jpeg)
    {
        if (_disposed || Interlocked.Exchange(ref _decoding, 1) == 1) return;
        ThreadPool.UnsafeQueueUserWorkItem(_ =>
        {
            Bitmap? bitmap = null;
            try
            {
                using var stream = new MemoryStream(jpeg, writable: false);
                bitmap = Bitmap.DecodeToWidth(stream, DecodeWidth, BitmapInterpolationMode.MediumQuality);
            }
            catch (Exception ex)
            {
                Log.Debug("Preview frame from {Url} could not be decoded: {Error}", Url, ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _decoding, 0);
            }

            if (bitmap != null) Dispatcher.UIThread.Post(() => Present(bitmap), DispatcherPriority.Background);
        }, null);
    }

    private void Present(Bitmap bitmap)
    {
        if (_disposed)
        {
            bitmap.Dispose();
            return;
        }

        _previous?.Dispose();
        _previous = _current;
        _current = bitmap;
        _show(bitmap);
    }

    private void OnConnectionChanged(bool receiving)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            _connection(receiving);
            if (!receiving) _show(null);
        });
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        _reader.Frame -= OnFrame;
        _reader.ConnectionChanged -= OnConnectionChanged;
        await _reader.DisposeAsync().ConfigureAwait(false);
        // Bitmaps are released on the UI thread, after the view stopped showing them.
        Dispatcher.UIThread.Post(() =>
        {
            _show(null);
            _previous?.Dispose();
            _current?.Dispose();
            _previous = _current = null;
        }, DispatcherPriority.Background);
    }
}
