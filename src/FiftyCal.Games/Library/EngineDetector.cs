namespace FiftyCal.Games.Library;

/// <summary>Finds a game's main exe and engine by the files in its folder. Bounded: never walks a whole drive.</summary>
public static class EngineDetector
{
    public const string Unreal = "Unreal Engine";
    public const string Unity = "Unity";
    public const string Godot = "Godot";
    public const string CryEngine = "CryEngine";
    public const string Source = "Source";
    public const string ReEngine = "RE Engine";

    private const int MaxFiles = 3000;

    /// <summary>Helpers, installers, crash reporters and anti-cheat launchers that are never the game.</summary>
    private static readonly string[] NotGame =
    [
        "unins", "crashreport", "crashhandler", "crashpad", "crash_report", "redist", "vcredist", "vc_redist", "dxsetup", "dxwebsetup", "setup", "installer", "easyanticheat",
        "eac_launcher", "battleye", "beservice", "ue4prereq", "ueprereq", "dotnet", "cleanup", "launcherhelper", "unitycrashhandler",
        "touchup", "quicksfv", "cefprocess", "cefsharp", "helper", "updater", "update", "reporter", "bugsplat", "dowser", "oalinst",
        "physx", "directx", "notification", "overlay", "service", "benchmark",
    ];

    /// <summary>The most likely main exe of the game in <paramref name="installDir"/>, or null.</summary>
    public static string? FindMainExe(string installDir, string? nameHint = null)
    {
        var candidates = new List<FileInfo>();
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            var seen = 0;
            foreach (var path in Directory.EnumerateFiles(installDir, "*.exe", options))
            {
                if (++seen > MaxFiles) break;
                var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
                if (NotGame.Any(name.Contains)) continue;
                // Unreal ships the real game in <Project>\Binaries\Win64 and a tiny bootstrap exe at the root: both are fine,
                // but the engine's own tools under Engine\ are not.
                if (path.Contains(@"\Engine\Binaries\", StringComparison.OrdinalIgnoreCase) || path.Contains("/Engine/Binaries/", StringComparison.OrdinalIgnoreCase)) continue;
                if (path.Contains(@"\_CommonRedist\", StringComparison.OrdinalIgnoreCase) || path.Contains("/_CommonRedist/", StringComparison.OrdinalIgnoreCase)) continue;
                candidates.Add(new FileInfo(path));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        if (candidates.Count == 0) return null;

        var shipping = candidates.FirstOrDefault(f => f.Name.Contains("-Shipping", StringComparison.OrdinalIgnoreCase));
        if (shipping is not null) return shipping.FullName;
        if (nameHint is { Length: > 0 })
        {
            var compact = Compact(nameHint);
            var byName = candidates.FirstOrDefault(f => Compact(Path.GetFileNameWithoutExtension(f.Name)) == compact);
            if (byName is not null) return byName.FullName;
        }
        // The game binary is almost always the biggest exe; prefer shallow ones on ties.
        return candidates.OrderByDescending(f => SafeLength(f)).ThenBy(f => f.FullName.Length).First().FullName;
    }

    /// <summary>Engine of the game, judged by the exe's folder and the install folder.</summary>
    public static string? Detect(string? exePath, string? installDir = null)
    {
        if (exePath is not null)
        {
            var dir = Path.GetDirectoryName(exePath) ?? "";
            var name = Path.GetFileNameWithoutExtension(exePath);
            if (exePath.Contains(@"\Binaries\Win64\", StringComparison.OrdinalIgnoreCase) || exePath.Contains(@"\Binaries\WinGDK\", StringComparison.OrdinalIgnoreCase)
                || exePath.Contains("/Binaries/Win64/", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("-Shipping", StringComparison.OrdinalIgnoreCase))
                return Unreal;
            if (File.Exists(Path.Combine(dir, "UnityPlayer.dll")) || File.Exists(Path.Combine(dir, "GameAssembly.dll")) || Directory.Exists(Path.Combine(dir, name + "_Data")))
                return Unity;
            if (Directory.Exists(Path.Combine(dir, "Engine", "Binaries"))) return Unreal;
            if (File.Exists(Path.Combine(dir, name + ".pck"))) return Godot;
            if (File.Exists(Path.Combine(dir, "CrySystem.dll"))) return CryEngine;
            if (File.Exists(Path.Combine(dir, "re_chunk_000.pak"))) return ReEngine;
            if (File.Exists(Path.Combine(dir, "bin", "engine.dll")) || File.Exists(Path.Combine(dir, "engine2.dll"))) return Source;
        }
        if (installDir is not null && Directory.Exists(installDir))
        {
            if (Directory.Exists(Path.Combine(installDir, "Engine", "Binaries"))) return Unreal;
            if (File.Exists(Path.Combine(installDir, "UnityPlayer.dll"))) return Unity;
            if (File.Exists(Path.Combine(installDir, "re_chunk_000.pak"))) return ReEngine;
        }
        return null;
    }

    /// <summary>Unreal project name: the folder that holds Binaries\Win64 next to Content (…\&lt;Project&gt;\Binaries\Win64\Game.exe).</summary>
    public static string? UnrealProjectName(string exePath)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(exePath) ?? "");
        // exe is in <Project>\Binaries\Win64 (or WinGDK): two levels up is the project folder.
        if (dir.Parent is { Name: var b } binaries && b.Equals("Binaries", StringComparison.OrdinalIgnoreCase) && binaries.Parent is { } project
            && !project.Name.Equals("Engine", StringComparison.OrdinalIgnoreCase))
            return project.Name;
        // Bootstrap exe at the root: look for <Root>\<Project>\Binaries\Win64.
        try
        {
            foreach (var sub in dir.EnumerateDirectories())
                if (!sub.Name.Equals("Engine", StringComparison.OrdinalIgnoreCase) && Directory.Exists(Path.Combine(sub.FullName, "Binaries")))
                    return sub.Name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Unity company and product name from &lt;Game&gt;_Data\app.info (two lines): the PlayerPrefs registry key.</summary>
    public static (string Company, string Product)? UnityAppInfo(string exePath)
    {
        var dir = Path.GetDirectoryName(exePath) ?? "";
        var file = Path.Combine(dir, Path.GetFileNameWithoutExtension(exePath) + "_Data", "app.info");
        try
        {
            if (!File.Exists(file)) return null;
            var lines = File.ReadAllLines(file);
            return lines.Length >= 2 && lines[0].Trim().Length > 0 && lines[1].Trim().Length > 0 ? (lines[0].Trim(), lines[1].Trim()) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static long SafeLength(FileInfo f)
    {
        try { return f.Length; }
        catch (IOException) { return 0; }
    }

    private static string Compact(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
