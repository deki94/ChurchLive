using System.Text.Json;
using ChurchLive.Shared;
using Serilog;

namespace ChurchLive.Engine;

/// <summary>
/// Remembers that a stream should be running, so an engine that crashed and was restarted resumes
/// streaming on its own. The flag is refreshed every minute while streaming and only honoured if it is
/// fresh (less than 10 minutes old): opening the app next Sunday must never start a stream by itself.
/// </summary>
internal sealed class ResumeState
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
    private static string FilePath => Path.Combine(AppPaths.DataDir, "engine-state.json");

    private sealed record Data(bool WantsStreaming, DateTimeOffset UpdatedAt);

    public static bool ShouldResume()
    {
        try
        {
            if (!File.Exists(FilePath)) return false;
            var data = JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath));
            return data is { WantsStreaming: true } && DateTimeOffset.Now - data.UpdatedAt < MaxAge;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Cannot read resume state");
            return false;
        }
    }

    public static void Write(bool wantsStreaming)
    {
        try
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new Data(wantsStreaming, DateTimeOffset.Now)));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Cannot write resume state");
        }
    }
}
