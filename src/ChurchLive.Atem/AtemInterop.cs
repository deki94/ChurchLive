using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using ChurchLive.Shared;
using Serilog;

namespace ChurchLive.Atem;

/// <summary>
/// Makes the .NET wrapper of the ATEM SDK (Interop.BMDSwitcherAPI.dll) match the ATEM Software Control installed on
/// this PC. Blackmagic changes COM interface IDs between SDK versions, so a wrapper built against one version cannot
/// talk to another. The installer ships a wrapper built from the SDK's IDL in {app}\atem; on first use ChurchLive
/// generates one from the installed BMDSwitcherAPI64.dll (once per ATEM Software Control version) and prefers it.
/// The wrapper is not copied next to the exe in the installed app, so the resolver below always decides which one loads.
/// </summary>
public static class AtemInterop
{
    private const string AssemblyName = "Interop.BMDSwitcherAPI";
    private static readonly TimeSpan GenerateTimeout = TimeSpan.FromSeconds(120);
    private static readonly object Gate = new();
    private static bool _prepared;
    private static string? _generatedPath;

    /// <summary>
    /// Call before the first use of any SDK type, on a background thread (may run PowerShell for a few seconds once).
    /// Never throws: on any problem the bundled wrapper is used.
    /// </summary>
    public static void Prepare()
    {
        lock (Gate)
        {
            if (_prepared) return;
            _prepared = true;
            AssemblyLoadContext.Default.Resolving += Resolve;
            try
            {
                _generatedPath = EnsureGenerated();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not generate the ATEM SDK wrapper for the installed ATEM Software Control; using the bundled one");
            }
        }
    }

    private static Assembly? Resolve(AssemblyLoadContext context, AssemblyName name)
    {
        if (!string.Equals(name.Name, AssemblyName, StringComparison.OrdinalIgnoreCase)) return null;

        var bundled = Path.Combine(AppContext.BaseDirectory, "atem", AssemblyName + ".dll");
        var path = _generatedPath is not null && File.Exists(_generatedPath) ? _generatedPath : bundled;
        if (!File.Exists(path)) return null;
        Log.Information("Loading ATEM SDK wrapper from {Path}", path);
        return context.LoadFromAssemblyPath(path);
    }

    private static string? EnsureGenerated()
    {
        var apiDll = FindInstalledApi();
        if (apiDll is null)
        {
            Log.Warning("ATEM Software Control (BMDSwitcherAPI64.dll) not found; install it to control the ATEM");
            return null;
        }

        var version = FileVersionInfo.GetVersionInfo(apiDll).FileVersion?.Trim() ?? "unknown";
        var target = Path.Combine(AppPaths.DataDir, "atem", Sanitize(version), AssemblyName + ".dll");
        if (File.Exists(target)) return target;

        var script = Path.Combine(AppContext.BaseDirectory, "tools", "gen-atem-interop.ps1");
        if (!File.Exists(script))
        {
            Log.Information("No interop generator next to the app (development build); using the build's ATEM SDK wrapper");
            return null;
        }

        Log.Information("Generating ATEM SDK wrapper for ATEM Software Control {Version} from {Api}", version, apiDll);
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-ApiDll", apiDll, "-Out", target })
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("powershell.exe did not start");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(GenerateTimeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("ATEM SDK wrapper generation timed out");
        }

        Log.Information("ATEM wrapper generator: {Output}", (stdout.Result + stderr.Result).Trim());
        if (process.ExitCode != 0 || !File.Exists(target))
        {
            throw new InvalidOperationException($"ATEM wrapper generator failed (exit code {process.ExitCode})");
        }

        return target;
    }

    private static string? FindInstalledApi()
    {
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                 })
        {
            var dir = Path.Combine(root, "Blackmagic Design");
            if (!Directory.Exists(dir)) continue;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
            var hit = Directory.EnumerateFiles(dir, "BMDSwitcherAPI64.dll", options).FirstOrDefault();
            if (hit is not null) return hit;
        }

        return null;
    }

    private static string Sanitize(string version)
        => string.Concat(version.Select(c => char.IsLetterOrDigit(c) || c == '.' ? c : '_'));
}
