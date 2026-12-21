using System.Buffers;
using Serilog;

namespace ChurchLive.Core.Video;

/// <summary>
/// Reads a camera's MJPEG preview stream (HTTP multipart/x-mixed-replace) and reports JPEG frames.
/// Frames are found by their JPEG start/end markers, so it works whatever boundary or headers the camera uses.
/// Reconnects forever with back-off; never throws. Preview only: nothing in the stream path depends on it.
/// </summary>
public sealed class MjpegReader : IAsyncDisposable
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private const int MaxFrameBytes = 4 * 1024 * 1024;

    private readonly string _url;
    private readonly TimeSpan _minFrameInterval;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    /// <param name="maxFps">Frames above this rate are skipped (saves decoding work in the UI).</param>
    public MjpegReader(string url, double maxFps)
    {
        _url = url;
        _minFrameInterval = TimeSpan.FromSeconds(1 / Math.Clamp(maxFps, 1, 60));
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    /// <summary>One complete JPEG image. Raised on a background thread; the array is the handler's to keep.</summary>
    public event Action<byte[]>? Frame;

    /// <summary>Raised when the stream is lost (true = receiving again). Background thread.</summary>
    public event Action<bool>? ConnectionChanged;

    public bool IsReceiving { get; private set; }

    private async Task RunAsync(CancellationToken ct)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ReadStreamAsync(ct).ConfigureAwait(false);
                failures = 0;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (failures++ == 0) Log.Information("Preview stream {Url} lost: {Error}", _url, ex.Message);
            }

            SetReceiving(false);
            var delay = TimeSpan.FromSeconds(Math.Min(10, 1 << Math.Min(failures, 4)));
            try { await Task.Delay(delay, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ReadStreamAsync(CancellationToken ct)
    {
        using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connect.CancelAfter(TimeSpan.FromSeconds(5));
        using var response = await Http.GetAsync(_url, HttpCompletionOption.ResponseHeadersRead, connect.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var frame = new MemoryStream();
        var inFrame = false;
        byte previous = 0;
        var lastEmit = DateTime.MinValue;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // A camera that stops sending must not leave us waiting forever.
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                var read = await stream.ReadAsync(buffer.AsMemory(), readTimeout.Token).ConfigureAwait(false);
                if (read == 0) throw new IOException("stream ended");

                var start = 0;
                for (var i = 0; i < read; i++)
                {
                    var b = buffer[i];
                    if (!inFrame)
                    {
                        if (previous == 0xFF && b == 0xD8)
                        {
                            inFrame = true;
                            frame.SetLength(0);
                            frame.WriteByte(0xFF);
                            start = i;
                        }
                    }
                    else if (previous == 0xFF && b == 0xD9)
                    {
                        frame.Write(buffer, start, i - start + 1);
                        inFrame = false;
                        var now = DateTime.UtcNow;
                        if (now - lastEmit >= _minFrameInterval)
                        {
                            lastEmit = now;
                            SetReceiving(true);
                            Frame?.Invoke(frame.ToArray());
                        }
                    }

                    previous = b;
                }

                if (inFrame)
                {
                    frame.Write(buffer, start, read - start);
                    if (frame.Length > MaxFrameBytes) throw new InvalidDataException("frame too large (not an MJPEG stream?)");
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void SetReceiving(bool receiving)
    {
        if (IsReceiving == receiving) return;
        IsReceiving = receiving;
        ConnectionChanged?.Invoke(receiving);
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        try { await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
        _cts.Dispose();
    }
}
