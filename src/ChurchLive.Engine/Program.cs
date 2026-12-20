using ChurchLive.Engine;
using ChurchLive.Shared;
using Serilog;

// ChurchLive.Engine: headless process that owns the program stream.
// Usage: ChurchLive.Engine [--output <rtmp(s)://... | file:C:/path/test.flv>] [--start]
//   --output  overrides the destination (handy for a local test recording without a stream key)
//   --start   starts streaming immediately (without waiting for the UI)
// ChurchLive.Engine --list-devices   prints the capture devices (names/ids to use in the config) and exits

if (args.Contains("--list-devices"))
{
    Gst.Init();
    foreach (var cls in new[] { "Video/Source", "Audio/Source" })
    {
        Console.WriteLine(cls);
        foreach (var d in Gst.ListDevices(cls)) Console.WriteLine($"  {d.Name}  [api={d.Api}] id={d.Id}");
    }

    return 0;
}

Logging.Init("Engine");
Log.Information("ChurchLive.Engine {Version} starting", typeof(StreamSession).Assembly.GetName().Version);

using var mutex = new Mutex(initiallyOwned: true, IpcNames.EngineMutex, out var createdNew);
if (!createdNew)
{
    Log.Warning("Another engine instance is already running, exiting");
    return 2;
}

string? outputOverride = null;
var startNow = false;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--output" when i + 1 < args.Length:
            outputOverride = args[++i];
            break;
        case "--start":
            startNow = true;
            break;
    }
}

string? unavailableReason = null;
try
{
    Gst.Init();
    Log.Information("GStreamer {Version} from {Root}", Gst.Version(), Gst.RootPath ?? "system");
    foreach (var e in PipelineBuilder.VideoEncoders)
    {
        Log.Information("Encoder {Element}: {Available}", e.Element, Gst.HasElement(e.Element) ? "available" : "missing");
    }
}
catch (Exception ex)
{
    // Keep running so the UI can show the problem instead of restarting a crashing engine forever.
    Log.Fatal(ex, "GStreamer could not be initialized");
    unavailableReason = "GStreamer could not be loaded, streaming is not possible. Reinstall ChurchLive.";
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

using var session = new StreamSession(
    configProvider: () => ConfigStore.Load().Engine, // re-read on every attempt so UI changes apply on restart
    locationProvider: target => outputOverride ?? BuildLocation(target),
    unavailableReason: unavailableReason);

if (unavailableReason is null && (startNow || ResumeState.ShouldResume()))
{
    Log.Information(startNow ? "Starting stream (--start)" : "Resuming stream after engine restart");
    session.Start();
}

var host = new EngineHost(session);
try
{
    await host.RunAsync(cts.Token);
}
finally
{
    session.Stop();
    Log.Information("Engine exiting");
    await Log.CloseAndFlushAsync();
}

return 0;

static string BuildLocation(StreamTargetConfig target)
{
    if (!target.HasKey) throw new InvalidOperationException($"No stream key for {target.Name}.");
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Stream keys are protected with Windows DPAPI.");
    return target.ServerUrl.TrimEnd('/') + "/" + SecretProtector.Unprotect(target.ProtectedStreamKey);
}
