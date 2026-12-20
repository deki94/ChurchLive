using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChurchLive.Shared;

public static class IpcNames
{
    /// <summary>Named pipe served by the engine process.</summary>
    public const string EnginePipe = "ChurchLive.Engine.v1";

    /// <summary>Named mutex that keeps a single engine instance per machine.</summary>
    public const string EngineMutex = "Global\\ChurchLive.Engine.v1";
}

public enum StreamState
{
    Idle,
    Starting,
    Live,
    Reconnecting,
    Stopping,
}

/// <summary>
/// One message on the engine pipe, serialized as a single JSON line.
/// Commands are idempotent ("stream.start" while live does nothing), so resending after a reconnect is safe.
/// </summary>
public sealed record IpcMessage
{
    public const string StreamStart = "stream.start";
    public const string StreamStop = "stream.stop";
    public const string Status = "status";
    public const string DevicesList = "devices.list";
    public const string Devices = "devices";

    public string Type { get; init; } = "";

    // ---- status payload (engine -> app), sent every second and doubles as heartbeat ----
    public StreamState? State { get; init; }
    public string? Encoder { get; init; }
    public string? VideoSource { get; init; }
    public string? Message { get; init; }
    public DateTimeOffset? LiveSince { get; init; }
    public int? ReconnectAttempt { get; init; }
    public bool? WantsStreaming { get; init; }
    public int? BitrateKbps { get; init; }
    public string? AudioSource { get; init; }

    // ---- devices payload (engine -> app), answer to devices.list ----
    public List<CaptureDevice>? VideoDevices { get; init; }
    public List<CaptureDevice>? AudioDevices { get; init; }
}

/// <summary>A capture device: <see cref="Id"/> is what goes into the config (device name for video, WASAPI id for audio).</summary>
public sealed record CaptureDevice(string Id, string Name);

/// <summary>Reads and writes <see cref="IpcMessage"/> JSON lines over a pipe stream.</summary>
public sealed class JsonLineChannel : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly PipeStream _pipe;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public JsonLineChannel(PipeStream pipe)
    {
        _pipe = pipe;
        _reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
        _writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
    }

    public bool IsConnected => _pipe.IsConnected;

    /// <summary>Returns null when the other side closed the pipe.</summary>
    public async Task<IpcMessage?> ReadAsync(CancellationToken ct)
    {
        while (true)
        {
            var line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) return null;
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                return JsonSerializer.Deserialize<IpcMessage>(line, JsonOptions);
            }
            catch (JsonException ex)
            {
                Serilog.Log.Warning(ex, "Ignoring malformed IPC line");
            }
        }
    }

    public async Task WriteAsync(IpcMessage message, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(message, JsonOptions);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _writer.WriteLineAsync(json.AsMemory(), ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await _writer.DisposeAsync().ConfigureAwait(false); } catch { /* pipe already broken */ }
        _reader.Dispose();
        await _pipe.DisposeAsync().ConfigureAwait(false);
        _writeLock.Dispose();
    }
}
