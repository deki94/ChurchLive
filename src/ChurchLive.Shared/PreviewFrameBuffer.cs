using System.IO.MemoryMappedFiles;

namespace ChurchLive.Shared;

/// <summary>
/// Shared memory that carries the small Program preview (BGRA) from the engine process to the UI.
/// One writer (engine), any number of readers. A sequence number makes torn frames detectable: it is odd while the
/// writer copies a frame, and a reader keeps a frame only when the number was even and unchanged around its copy.
/// Nothing blocks: if a reader is slow it simply misses frames.
/// </summary>
public sealed unsafe class PreviewFrameBuffer : IDisposable
{
    public const int Width = 640;
    public const int Height = 360;
    public const int Stride = Width * 4;
    public const int FrameBytes = Stride * Height;

    private const string MapName = "ChurchLive.ProgramPreview.v1";
    private const int Magic = 0x564C4843; // "CHLV"
    private const int HeaderBytes = 64;
    private const long TotalBytes = HeaderBytes + FrameBytes;

    // Header layout (offsets in bytes).
    private const int MagicOffset = 0;
    private const int SequenceOffset = 8;
    private const int TimestampOffset = 16;

    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _base;

    private PreviewFrameBuffer(MemoryMappedFile map)
    {
        _map = map;
        _view = map.CreateViewAccessor(0, TotalBytes);
        byte* p = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        _base = p + _view.PointerOffset;
    }

    /// <summary>Creates (or reuses) the buffer. Engine side.</summary>
    public static PreviewFrameBuffer CreateWriter()
    {
        var buffer = new PreviewFrameBuffer(OperatingSystem.IsWindows()
            ? MemoryMappedFile.CreateOrOpen(MapName, TotalBytes)
            : MemoryMappedFile.CreateFromFile(UnixPath(), FileMode.OpenOrCreate, null, TotalBytes));
        *(int*)(buffer._base + MagicOffset) = Magic;
        return buffer;
    }

    /// <summary>Opens the buffer if the engine has created it; null otherwise. UI side.</summary>
    public static PreviewFrameBuffer? TryOpenReader()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return new PreviewFrameBuffer(MemoryMappedFile.OpenExisting(MapName));
            var path = UnixPath();
            if (!File.Exists(path) || new FileInfo(path).Length < TotalBytes) return null;
            return new PreviewFrameBuffer(MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, TotalBytes));
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Named maps only exist on Windows; elsewhere (development builds) a file in the temp folder stands in.
    private static string UnixPath() => Path.Combine(Path.GetTempPath(), MapName + ".shm");

    private long* SequencePtr => (long*)(_base + SequenceOffset);
    private long* TimestampPtr => (long*)(_base + TimestampOffset);
    private byte* Pixels => _base + HeaderBytes;

    /// <summary>Sequence number of the last complete frame (even), or the frame being written (odd).</summary>
    public long Sequence => Volatile.Read(ref *SequencePtr);

    /// <summary>Copies one BGRA frame with <see cref="Stride"/> bytes per row into the buffer. Engine side.</summary>
    public void Write(byte* source, int length)
    {
        if (length < FrameBytes) return;
        var seq = Volatile.Read(ref *SequencePtr);
        if ((seq & 1) == 1) seq++; // a previous writer died mid-frame
        Volatile.Write(ref *SequencePtr, seq + 1);
        Interlocked.MemoryBarrier();
        Buffer.MemoryCopy(source, Pixels, FrameBytes, FrameBytes);
        Volatile.Write(ref *TimestampPtr, DateTime.UtcNow.Ticks);
        Interlocked.MemoryBarrier();
        Volatile.Write(ref *SequencePtr, seq + 2);
    }

    /// <summary>Marks the picture as stale (the engine stopped sending). Engine side.</summary>
    public void Clear() => Volatile.Write(ref *TimestampPtr, 0);

    /// <summary>
    /// Copies the newest frame into <paramref name="destination"/> (at least <see cref="FrameBytes"/> long) when it is
    /// newer than <paramref name="lastSequence"/>. Returns false when there is no new, complete and recent frame.
    /// </summary>
    public bool TryRead(Span<byte> destination, ref long lastSequence, TimeSpan maxAge)
    {
        if (destination.Length < FrameBytes || *(int*)(_base + MagicOffset) != Magic) return false;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var before = Volatile.Read(ref *SequencePtr);
            if ((before & 1) == 1) { Thread.SpinWait(50); continue; }
            if (before == lastSequence) return false;

            var ticks = Volatile.Read(ref *TimestampPtr);
            if (ticks == 0 || DateTime.UtcNow.Ticks - ticks > maxAge.Ticks) return false;

            new ReadOnlySpan<byte>(Pixels, FrameBytes).CopyTo(destination);
            Interlocked.MemoryBarrier();
            if (Volatile.Read(ref *SequencePtr) != before) continue; // torn frame, try again

            lastSequence = before;
            return true;
        }

        return false;
    }

    /// <summary>True when the engine wrote a frame within <paramref name="maxAge"/>.</summary>
    public bool HasRecentFrame(TimeSpan maxAge)
    {
        var ticks = Volatile.Read(ref *TimestampPtr);
        return ticks != 0 && DateTime.UtcNow.Ticks - ticks <= maxAge.Ticks;
    }

    public void Dispose()
    {
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _map.Dispose();
    }
}
