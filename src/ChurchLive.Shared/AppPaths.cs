namespace ChurchLive.Shared;

/// <summary>
/// Well-known file system locations shared by all ChurchLive processes.
/// Everything lives under %ProgramData%\ChurchLive so the config can be copied to another PC.
/// </summary>
public static class AppPaths
{
    /// <summary>Overrides the data directory (useful for tests or portable installs).</summary>
    public const string DataDirEnvVar = "CHURCHLIVE_DATA_DIR";

    public static string DataDir
    {
        get
        {
            var overrideDir = Environment.GetEnvironmentVariable(DataDirEnvVar);
            var dir = !string.IsNullOrWhiteSpace(overrideDir)
                ? overrideDir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ChurchLive");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string ConfigFile => Path.Combine(DataDir, "churchlive.json");

    public static string LogDir
    {
        get
        {
            var dir = Path.Combine(DataDir, "logs");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
