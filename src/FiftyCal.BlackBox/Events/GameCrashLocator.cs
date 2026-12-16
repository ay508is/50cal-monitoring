using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FiftyCal.BlackBox.Events;

/// <summary>
/// A crash report written by the game engine itself (today: Unreal Engine 4/5 crash folders and NVIDIA Aftermath
/// GPU crash dumps, *.nv-gpudmp). Many games catch their own crashes with the engine's crash reporter, so Windows logs
/// no "Application Error 1000" and the black box would otherwise see nothing.
/// </summary>
/// <param name="CrashType">As the engine names it: GPUCrash, Crash, Assert, Ensure, Hang, AbnormalShutdown, OutOfMemory...</param>
/// <param name="ThreadStuck">Unreal's Misc.IsStuck: a game thread stopped making progress (in a GPU crash usually the thread waiting for the GPU).</param>
/// <param name="GpuDumps">NVIDIA Aftermath GPU crash dumps (*.nv-gpudmp) of this crash.</param>
/// <param name="LogLines">Error lines from the end of the game's log (GPU/D3D/Vulkan errors, fatal errors), oldest first.</param>
public sealed record GameCrash(
    DateTimeOffset Time,
    string Folder,
    string Engine,
    string? Game,
    string? Executable,
    string? EngineVersion,
    string CrashType,
    string? ErrorMessage,
    double? SecondsSinceStart,
    bool? OnBattery,
    bool? OutOfMemory,
    bool? ThreadStuck,
    string? Rhi,
    string? GpuName,
    string? GpuDriverVersion,
    string? GpuDriverDate,
    bool? Aftermath,
    string? CpuName,
    IReadOnlyList<string> CallStack,
    IReadOnlyList<string> GpuDumps,
    IReadOnlyList<string> LogLines)
{
    /// <summary>The GPU stopped executing the game's commands (device removed / hung / page fault), not a bug on the CPU side.</summary>
    public bool IsGpuCrash =>
        CrashType.Equals("GPUCrash", StringComparison.OrdinalIgnoreCase) || GpuDumps.Count > 0
        || (ErrorMessage ?? "").Contains("Aftermath", StringComparison.OrdinalIgnoreCase)
        || (ErrorMessage ?? "").Contains("GPU crash", StringComparison.OrdinalIgnoreCase)
        || (ErrorMessage ?? "").Contains("DEVICE_REMOVED", StringComparison.OrdinalIgnoreCase)
        || (ErrorMessage ?? "").Contains("DEVICE_HUNG", StringComparison.OrdinalIgnoreCase);

    public bool IsOutOfMemory => OutOfMemory == true || CrashType.Equals("OutOfMemory", StringComparison.OrdinalIgnoreCase);

    /// <summary>Exe without extension and path, lower case: groups the crash with game sessions and Windows events.</summary>
    public string Key => (Executable ?? Game ?? "game").ToLowerInvariant();

    public string DisplayName => Game is { Length: > 0 } g && Executable is { Length: > 0 } e && !g.Contains(e, StringComparison.OrdinalIgnoreCase)
        ? $"{g} ({e}.exe)"
        : Executable is { Length: > 0 } e2 ? e2 + ".exe" : Game ?? "game";
}

public interface IGameCrashLocator
{
    IReadOnlyList<GameCrash> Find(DateTimeOffset from, DateTimeOffset to);
}

public sealed class NoGameCrashes : IGameCrashLocator
{
    public IReadOnlyList<GameCrash> Find(DateTimeOffset from, DateTimeOffset to) => Array.Empty<GameCrash>();
}

/// <summary>
/// Finds engine crash reports in every user profile:
///   %LocalAppData%\{Project}\Saved\Crashes\{crash}\CrashContext.runtime-xml (+ game log, UEMinidump.dmp, *.nv-gpudmp),
///   %LocalAppData%\{Project}\Saved\Crashes\*.nv-gpudmp and %LocalAppData%\{Project}\Saved\Logs\*.nv-gpudmp.
/// The service runs as SYSTEM, so C:\Users\* is scanned, not only its own profile. Only folders changed in the time
/// window are opened, so a scan is a directory listing per game, cheap enough to run every minute.
/// </summary>
public sealed partial class GameCrashLocator : IGameCrashLocator
{
    /// <summary>GUESS: the end of a log is where the GPU/driver errors are; 2 MB covers the last minutes of even chatty games.</summary>
    private const int LogTailBytes = 2 * 1024 * 1024;
    private const int MaxLogLines = 15;
    private const int MaxCallStackLines = 12;

    private readonly Func<IEnumerable<string>> _localAppDataRoots;

    public GameCrashLocator(Func<IEnumerable<string>>? localAppDataRoots = null)
    {
        _localAppDataRoots = localAppDataRoots ?? DefaultRoots;
    }

    /// <summary>%LocalAppData% of this account and of every profile in C:\Users.</summary>
    public static IEnumerable<string> DefaultRoots()
    {
        var own = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (own.Length > 0) yield return own;
        if (!OperatingSystem.IsWindows()) yield break;
        var users = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "Users");
        foreach (var profile in SafeDirs(users))
            yield return Path.Combine(profile, "AppData", "Local");
    }

    public IReadOnlyList<GameCrash> Find(DateTimeOffset from, DateTimeOffset to)
    {
        var result = new List<GameCrash>();
        var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in _localAppDataRoots().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var project in SafeDirs(root))
            {
                var saved = Path.Combine(project, "Saved");
                var crashes = Path.Combine(saved, "Crashes");
                if (Directory.Exists(crashes) && Recent(crashes, from))
                {
                    foreach (var dir in SafeDirs(crashes))
                    {
                        if (!InWindow(Directory.GetLastWriteTimeUtc(dir), from, to) || !seenFolders.Add(dir)) continue;
                        if (TryReadFolder(dir) is { } c && c.Time >= from && c.Time <= to) result.Add(c);
                    }
                }
                // Loose GPU dumps (Aftermath writes next to the log in some engine versions).
                foreach (var loose in new[] { crashes, Path.Combine(saved, "Logs") })
                {
                    if (!Directory.Exists(loose) || !Recent(loose, from)) continue;
                    foreach (var dump in SafeFiles(loose, "*.nv-gpudmp"))
                    {
                        var t = new DateTimeOffset(File.GetLastWriteTimeUtc(dump), TimeSpan.Zero);
                        if (!InWindow(t.UtcDateTime, from, to)) continue;
                        if (result.Any(r => r.GpuDumps.Contains(dump, StringComparer.OrdinalIgnoreCase))) continue;
                        if (TryReadGpuDump(dump) is { } c) result.Add(c);
                    }
                }
            }
        }
        // One crash can leave a folder and a loose dump: keep the folder (it has the log).
        var merged = new List<GameCrash>();
        foreach (var c in result.OrderBy(c => c.Time))
        {
            var twin = merged.FirstOrDefault(m => m.Key == c.Key && Math.Abs((m.Time - c.Time).TotalSeconds) <= 120);
            if (twin is null) { merged.Add(c); continue; }
            var keep = twin.LogLines.Count >= c.LogLines.Count ? twin : c;
            merged[merged.IndexOf(twin)] = keep with { GpuDumps = twin.GpuDumps.Concat(c.GpuDumps).Distinct(StringComparer.OrdinalIgnoreCase).ToList() };
        }
        return merged;
    }

    /// <summary>Reads one Unreal crash folder. Null if it has no crash context.</summary>
    public static GameCrash? TryReadFolder(string dir)
    {
        try
        {
            var context = SafeFiles(dir, "CrashContext.runtime-xml").FirstOrDefault();
            var gpuDumps = SafeFiles(dir, "*.nv-gpudmp").ToList();
            string? xml = context is not null ? ReadText(context) : null;
            if (xml is null && gpuDumps.Count > 0) xml = ExtractEmbeddedXml(File.ReadAllBytes(gpuDumps[0]));
            if (xml is null) return null;
            var time = new DateTimeOffset(File.GetLastWriteTimeUtc(context ?? gpuDumps[0]), TimeSpan.Zero);
            var log = SafeFiles(dir, "*.log").OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
            return Parse(xml, dir, time, gpuDumps, log is null ? Array.Empty<string>() : ErrorLines(ReadTail(log)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Reads an NVIDIA Aftermath dump on its own. The GPU state inside is encrypted (only NVIDIA's library and the
    /// game's debug info decode it), but Unreal appends its crash context as plain XML.</summary>
    public static GameCrash? TryReadGpuDump(string path)
    {
        try
        {
            var time = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            var xml = ExtractEmbeddedXml(File.ReadAllBytes(path));
            var folder = Path.GetDirectoryName(path) ?? "";
            if (xml is not null) return Parse(xml, folder, time, [path], Array.Empty<string>());
            return new GameCrash(time, folder, "unknown", null, null, null, "GPUCrash", "NVIDIA Aftermath GPU crash dump", null, null, null, null,
                null, null, null, null, true, null, Array.Empty<string>(), [path], Array.Empty<string>());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static string? ExtractEmbeddedXml(byte[] data)
    {
        var start = IndexOf(data, "<FGenericCrashContext"u8);
        if (start < 0) return null;
        var end = IndexOf(data, "</FGenericCrashContext>"u8, start);
        if (end < 0) return null;
        return Encoding.UTF8.GetString(data, start, end - start + "</FGenericCrashContext>".Length);
    }

    /// <summary>Parses Unreal's FGenericCrashContext XML. Tolerant: tags are read one by one, a broken file still gives what it has.</summary>
    public static GameCrash Parse(string xml, string folder, DateTimeOffset time, IReadOnlyList<string> gpuDumps, IReadOnlyList<string> logLines)
    {
        string? Tag(string name)
        {
            var m = Regex.Match(xml, $"<{Regex.Escape(name)}>(.*?)</{Regex.Escape(name)}>", RegexOptions.Singleline | RegexOptions.CultureInvariant);
            if (!m.Success) return null;
            var v = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
            return v.Length == 0 ? null : v;
        }
        bool? Bool(string name) => Tag(name) switch
        {
            null => null,
            var v when v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) => true,
            var v when v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase) => false,
            _ => null,
        };

        var game = Tag("GameName");
        if (game is not null && game.StartsWith("UE-", StringComparison.Ordinal)) game = game[3..];
        var exe = Tag("ExecutableName");
        var seconds = double.TryParse(Tag("SecondsSinceStart"), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : (double?)null;
        var stack = (Tag("CallStack") ?? "")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(MaxCallStackLines).ToList();
        var crashType = Tag("CrashType") ?? (Bool("IsAssert") == true ? "Assert" : Bool("IsEnsure") == true ? "Ensure" : Bool("IsStall") == true ? "Hang" : "Crash");
        var aftermath = Bool("RHI.Aftermath");
        return new GameCrash(time, folder, "Unreal Engine", game, exe, Tag("EngineVersion"), crashType, Tag("ErrorMessage"), seconds,
            Bool("IsRunningOnBattery"), Bool("MemoryStats.bIsOOM"), Bool("Misc.IsStuck"),
            Tag("RHI.RHIName"), Tag("RHI.AdapterName") ?? Tag("Misc.PrimaryGPUBrand"), Tag("RHI.UserDriverVersion"), Tag("RHI.DriverDate"),
            aftermath, Tag("Misc.CPUBrand"), stack, gpuDumps, logLines);
    }

    /// <summary>Error lines that explain a crash: GPU/driver/API errors and fatal errors. Oldest first, at most <see cref="MaxLogLines"/>.</summary>
    public static IReadOnlyList<string> ErrorLines(string log)
    {
        var lines = log.Split('\n');
        var picked = new List<string>();
        for (var i = lines.Length - 1; i >= 0 && picked.Count < MaxLogLines; i--)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || !Interesting().IsMatch(line)) continue;
            // Unreal prefixes every line with [2026.12.16-13.14.38:123][456]: keep the time, drop the frame counter.
            line = Prefix().Replace(line, "[$1] ");
            if (line.Length > 300) line = line[..299] + "…";
            if (!picked.Contains(line)) picked.Add(line);
        }
        picked.Reverse();
        return picked;
    }

    [GeneratedRegex(@"GPU ?crash|GPUCrash|DXGI_ERROR|DEVICE_REMOVED|DEVICE_HUNG|DEVICE_RESET|Aftermath|VK_ERROR|Fatal error|Unhandled Exception|Assertion failed|out of (video )?memory|OutOfMemory|PageFault|page fault|LogD3D1[12]RHI: Error|LogRHI: Error|LogVulkanRHI: Error|LogWindows: Error|TDR|nvwgf2um|nvlddmkm", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Interesting();

    [GeneratedRegex(@"^\[(\d{4}\.\d{2}\.\d{2}-\d{2}\.\d{2}\.\d{2}:\d{3})\]\[\s*\d+\]\s*", RegexOptions.CultureInvariant)]
    private static partial Regex Prefix();

    private static string ReadTail(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length > LogTailBytes) fs.Seek(-LogTailBytes, SeekOrigin.End);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string? ReadText(string path)
    {
        // Unreal writes the context as UTF-8 or UTF-16 depending on the version; StreamReader detects the BOM.
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length > 4 * 1024 * 1024) return null;
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static int IndexOf(byte[] data, ReadOnlySpan<byte> needle, int start = 0)
    {
        var i = data.AsSpan(start).IndexOf(needle);
        return i < 0 ? -1 : i + start;
    }

    private static bool Recent(string dir, DateTimeOffset from)
    {
        // A new crash folder/file changes the parent's write time; a minute of slack for coarse timestamps.
        try { return Directory.GetLastWriteTimeUtc(dir) >= from.UtcDateTime.AddMinutes(-1); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool InWindow(DateTime utc, DateTimeOffset from, DateTimeOffset to) =>
        utc >= from.UtcDateTime.AddMinutes(-1) && utc <= to.UtcDateTime.AddMinutes(1);

    private static IEnumerable<string> SafeDirs(string root)
    {
        try { return Directory.Exists(root) ? Directory.EnumerateDirectories(root).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }

    private static IEnumerable<string> SafeFiles(string dir, string pattern)
    {
        try { return Directory.EnumerateFiles(dir, pattern).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }
}
