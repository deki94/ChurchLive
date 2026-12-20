using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChurchLive.Shared;

/// <summary>Loads and saves <see cref="ChurchLiveConfig"/> atomically.</summary>
public static class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>Loads the config; creates a default file when none exists. Never throws for a broken file.</summary>
    public static ChurchLiveConfig Load(string? path = null)
    {
        path ??= AppPaths.ConfigFile;
        if (!File.Exists(path))
        {
            var fresh = new ChurchLiveConfig();
            Save(fresh, path);
            return fresh;
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<ChurchLiveConfig>(json, JsonOptions) ?? new ChurchLiveConfig();
        }
        catch (Exception ex)
        {
            // A corrupted config must never prevent the app from starting during a service.
            var backup = path + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            try { File.Copy(path, backup, overwrite: true); } catch { /* best effort */ }
            Serilog.Log.Error(ex, "Config {Path} is invalid, using defaults (copy saved to {Backup})", path, backup);
            return new ChurchLiveConfig();
        }
    }

    /// <summary>Writes to a temp file first, then replaces the original, so a crash never leaves half a file.</summary>
    public static void Save(ChurchLiveConfig config, string? path = null)
    {
        path ??= AppPaths.ConfigFile;
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }
}
