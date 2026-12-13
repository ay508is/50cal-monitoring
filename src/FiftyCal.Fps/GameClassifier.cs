using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace FiftyCal.Fps;

/// <summary>
/// Decides whether a process that presents frames is a game, so FPS of browsers, IDEs and Electron apps never
/// reaches the logs, the black box or the overlay. See <see cref="FpsOptions.GamesOnly"/> for the rules.
/// Results are cached per process id; "game" is sticky (an alt-tabbed game that goes windowed stays a game),
/// "not a game" is re-checked when the present mode changes (a game that starts windowed and goes fullscreen).
/// </summary>
public sealed class GameClassifier
{
    private readonly FpsOptions _options;
    private readonly HashSet<string> _exclude;
    private readonly HashSet<string> _games;
    private readonly Func<int, string?> _imagePath;
    private readonly Func<string, bool> _isElectron;
    private readonly Dictionary<int, Entry> _cache = new();

    public GameClassifier(FpsOptions options, Func<int, string?>? imagePath = null, Func<string, bool>? isElectron = null)
    {
        _options = options;
        _exclude = new HashSet<string>(options.ExcludeProcesses, StringComparer.OrdinalIgnoreCase);
        _games = new HashSet<string>(options.GameProcesses, StringComparer.OrdinalIgnoreCase);
        _imagePath = imagePath ?? ImagePath;
        _isElectron = isElectron ?? IsElectronApp;
    }

    public bool IsExcluded(string processName) => _exclude.Contains(processName);

    /// <summary>Not thread-safe: called under the tracker's lock.</summary>
    public bool IsGame(string processName, int pid, string? presentMode)
    {
        if (_exclude.Contains(processName)) return false;
        if (_games.Contains(processName)) return true;
        if (!_options.GamesOnly) return true;

        if (_cache.TryGetValue(pid, out var e) && e.Name == processName)
        {
            if (e.IsGame || e.CheckedMode == presentMode) return e.IsGame;
        }
        else
        {
            e = new Entry(processName, _imagePath(pid));
        }

        var path = e.Path;
        bool game;
        if (path is not null && _options.GamePathHints.Any(h => path.Contains(h, StringComparison.OrdinalIgnoreCase)))
            game = true;
        else if (path is not null && SafeIsElectron(path))
            game = false;
        else
            // GUESS: fullscreen / borderless games get "Hardware: Independent Flip" or "Hardware: Legacy Flip";
            // windowed apps are "Composed: ...". The big browsers that can also go fullscreen are in ExcludeProcesses.
            game = presentMode?.StartsWith("Hardware", StringComparison.OrdinalIgnoreCase) == true;

        _cache[pid] = e with { IsGame = game, CheckedMode = presentMode };
        return game;
    }

    /// <summary>Drops cached decisions of processes that are gone (pids get reused).</summary>
    public void Forget(int pid) => _cache.Remove(pid);

    /// <summary>Keeps the cache small: non-game decisions are cheap to redo.</summary>
    public void Trim(int max = 256)
    {
        if (_cache.Count <= max) return;
        foreach (var pid in _cache.Where(p => !p.Value.IsGame).Select(p => p.Key).ToList()) _cache.Remove(pid);
    }

    private bool SafeIsElectron(string path)
    {
        try { return _isElectron(path); }
        catch (Exception) { return false; }
    }

    /// <summary>Electron apps (VS Code, Discord, Claude, Slack...) ship resources\app.asar next to the exe.</summary>
    public static bool IsElectronApp(string exePath)
    {
        var dir = Path.GetDirectoryName(exePath);
        return dir is not null && (File.Exists(Path.Combine(dir, "resources", "app.asar")) || Directory.Exists(Path.Combine(dir, "resources", "app.asar.unpacked")));
    }

    /// <summary>Full exe path, or null. Uses PROCESS_QUERY_LIMITED_INFORMATION, which also works for anti-cheat protected games.</summary>
    public static string? ImagePath(int pid)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try { return QueryImagePath(pid); }
        catch (Exception) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static string? QueryImagePath(int pid)
    {
        const uint ProcessQueryLimitedInformation = 0x1000;
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = (uint)sb.Capacity;
            return QueryFullProcessImageNameW(handle, 0, sb, ref size) ? sb.ToString(0, (int)size) : null;
        }
        finally { CloseHandle(handle); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private sealed record Entry(string Name, string? Path, bool IsGame = false, string? CheckedMode = null);
}
