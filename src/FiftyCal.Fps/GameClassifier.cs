using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace FiftyCal.Fps;

/// <summary>What the classifier decided about one process, and why. Drained by the PresentMon runner into the agent log.</summary>
public sealed record GameDecision(string ProcessName, int ProcessId, bool IsGame, string Reason, string? Path, string? PresentMode);

/// <summary>
/// Decides whether a process that presents frames is a game, so FPS of browsers, IDEs and Electron apps never
/// reaches the logs, the black box or the overlay. See <see cref="FpsOptions.GamesOnly"/> for the rules.
/// Results are cached per process id; "game" is sticky (an alt-tabbed game that goes windowed stays a game),
/// "not a game" is re-checked when the present mode changes (a game that starts windowed and goes fullscreen)
/// and whenever the process has presented steadily for <see cref="FpsOptions.SteadyWindow"/>.
///
/// Why not just the launcher folder or "fullscreen": Genshin Impact (HoYoPlay folder, Unity, DX11 "blt" swap chain)
/// presents as "Composed: Copy with GPU GDI" even in fullscreen, and Silver Palace installs into its own launcher folder,
/// so neither rule saw them. The game engine files next to the exe and steady presentation catch any such game.
/// </summary>
public sealed class GameClassifier
{
    private readonly FpsOptions _options;
    private readonly HashSet<string> _exclude;
    private readonly HashSet<string> _games;
    private readonly Func<int, string?> _imagePath;
    private readonly Func<string, bool> _isElectron;
    private readonly Func<string, string?> _engineOf;
    private readonly Dictionary<int, Entry> _cache = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<GameDecision> _decisions = new();

    public GameClassifier(FpsOptions options, Func<int, string?>? imagePath = null, Func<string, bool>? isElectron = null,
        Func<string, string?>? engineOf = null)
    {
        _options = options;
        _exclude = new HashSet<string>(options.ExcludeProcesses, StringComparer.OrdinalIgnoreCase);
        _games = new HashSet<string>(options.GameProcesses, StringComparer.OrdinalIgnoreCase);
        _imagePath = imagePath ?? ImagePath;
        _isElectron = isElectron ?? IsWebApp;
        _engineOf = engineOf ?? GameEngine;
    }

    public bool IsExcluded(string processName) => _exclude.Contains(processName);

    /// <summary>
    /// Decisions made since the last call: every process the first time it is classified, when it becomes a game,
    /// and when it presented steadily but was still not taken for a game. Thread-safe.
    /// </summary>
    public List<GameDecision> TakeDecisions()
    {
        var list = new List<GameDecision>();
        while (_decisions.TryDequeue(out var d)) list.Add(d);
        return list;
    }

    /// <summary>
    /// Not thread-safe: called under the tracker's lock. <paramref name="timeMs"/> is the frame's time (ms, any clock);
    /// with it the classifier also counts how steadily the process presents. Without it (NaN) that rule is off.
    /// </summary>
    public bool IsGame(string processName, int pid, string? presentMode, double timeMs = double.NaN)
    {
        if (_exclude.Contains(processName)) return false;
        if (_games.Contains(processName)) return true;
        if (!_options.GamesOnly) return true;

        if (!_cache.TryGetValue(pid, out var e) || e.Name != processName)
        {
            e = new Entry(processName, _imagePath(pid));
            _cache[pid] = e;
            Decide(e, pid, presentMode);
        }
        else if (!e.IsGame && e.CheckedMode != presentMode)
        {
            Decide(e, pid, presentMode);
        }
        if (e.IsGame) return true;

        // Rule 5: a process that presents frames steadily, many times a second, for SteadyWindow is drawing a game
        // (ordinary desktop apps present only when something changes). Browsers, video players and launchers with
        // animated backgrounds also present steadily: they are in ExcludeProcesses, Electron/CEF apps are dropped above.
        if (!e.WebApp && _options.SteadyWindow > TimeSpan.Zero && double.IsFinite(timeMs) && e.Count(timeMs, _options, out var fps))
        {
            if (fps is { } f)
            {
                e.IsGame = true;
                e.Reason = $"presents steadily, {f:0} FPS for {_options.SteadyWindow.TotalSeconds:0} s ({presentMode ?? "unknown mode"})";
                Report(e, pid, presentMode);
                return true;
            }
            if (!e.SteadyRejectReported)
            {
                e.SteadyRejectReported = true;
                e.Reason = $"not steady: {e.LastFps:0} FPS, frames in {e.LastActivePercent:0}% of seconds";
                Report(e, pid, presentMode);
            }
        }
        return false;
    }

    private void Decide(Entry e, int pid, string? presentMode)
    {
        var path = e.Path;
        e.CheckedMode = presentMode;
        if (path is not null && _options.GamePathHints.FirstOrDefault(h => path.Contains(h, StringComparison.OrdinalIgnoreCase)) is { } hint)
            (e.IsGame, e.Reason) = (true, $"game library folder ({hint.Trim('\\')})");
        else if (path is not null && (e.Engine ??= SafeEngine(path)) is { Length: > 0 } engine)
            (e.IsGame, e.Reason) = (true, $"game engine files next to the exe ({engine})");
        else if (path is not null && (e.WebApp || SafeIsElectron(path)))
            (e.IsGame, e.WebApp, e.Reason) = (false, true, "Electron/CEF app");
        // GUESS: exclusive fullscreen / independent flip ("Hardware: ...") is almost always a game; the big browsers
        // that can also go fullscreen are in ExcludeProcesses.
        else if (presentMode?.StartsWith("Hardware", StringComparison.OrdinalIgnoreCase) == true)
            (e.IsGame, e.Reason) = (true, $"fullscreen / independent flip ({presentMode})");
        else
            (e.IsGame, e.Reason) = (false, path is null
                ? $"windowed ({presentMode ?? "unknown mode"}), exe path not readable; waiting for steady frames"
                : $"windowed ({presentMode ?? "unknown mode"}), not in a game folder; waiting for steady frames");
        if (!e.Reported || e.IsGame) Report(e, pid, presentMode);
    }

    private void Report(Entry e, int pid, string? presentMode)
    {
        e.Reported = true;
        if (_decisions.Count < 200) _decisions.Enqueue(new GameDecision(e.Name, pid, e.IsGame, e.Reason, e.Path, presentMode));
    }

    /// <summary>Drops cached decisions of processes that are gone (pids get reused).</summary>
    public void Forget(int pid) => _cache.Remove(pid);

    /// <summary>Keeps the cache small: non-game decisions are cheap to redo.</summary>
    public void Trim(int max = 256)
    {
        if (_cache.Count <= max) return;
        foreach (var pid in _cache.Where(p => !p.Value.IsGame).Select(p => p.Key).ToList()) _cache.Remove(pid);
    }

    private string SafeEngine(string path)
    {
        try { return _engineOf(path) ?? ""; }
        catch (Exception) { return ""; }
    }

    /// <summary>
    /// Name of the game engine whose runtime files sit next to the exe, or null. Works for windowed games anywhere on
    /// disk: Unity (Genshin Impact, Honkai: Star Rail, most indie games), Unreal (Wuthering Waves, *-Shipping.exe),
    /// Godot, CryEngine and Steamworks games. Games on other engines are caught by the steady-frames rule.
    /// </summary>
    public static string? GameEngine(string exePath)
    {
        var dir = Path.GetDirectoryName(exePath);
        if (dir is null) return null;
        var name = Path.GetFileNameWithoutExtension(exePath);
        if (name.EndsWith("-Shipping", StringComparison.OrdinalIgnoreCase)
            || exePath.Contains(@"\Binaries\Win64\", StringComparison.OrdinalIgnoreCase)
            || exePath.Contains(@"\Binaries\WinGDK\", StringComparison.OrdinalIgnoreCase))
            return "Unreal Engine";
        if (File.Exists(Path.Combine(dir, "UnityPlayer.dll")) || File.Exists(Path.Combine(dir, "GameAssembly.dll"))
            || Directory.Exists(Path.Combine(dir, name + "_Data")))
            return "Unity";
        if (Directory.Exists(Path.Combine(dir, "Engine", "Binaries")))
            return "Unreal Engine";
        if (File.Exists(Path.Combine(dir, name + ".pck")))
            return "Godot";
        if (File.Exists(Path.Combine(dir, "CrySystem.dll")))
            return "CryEngine";
        if (File.Exists(Path.Combine(dir, "steam_api64.dll")) || File.Exists(Path.Combine(dir, "steam_api.dll")))
            return "Steamworks";
        return null;
    }

    /// <summary>Electron or CEF apps: web pages in a window, never games (Discord, VS Code, launchers built on CEF).</summary>
    public static bool IsWebApp(string exePath) =>
        IsElectronApp(exePath) || (Path.GetDirectoryName(exePath) is { } dir && File.Exists(Path.Combine(dir, "libcef.dll"))
                                   && GameEngine(exePath) is null);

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

    private sealed class Entry(string name, string? path)
    {
        public string Name { get; } = name;
        public string? Path { get; } = path;
        public bool IsGame { get; set; }
        public string Reason { get; set; } = "";
        public string? CheckedMode { get; set; }
        public string? Engine { get; set; }
        public bool WebApp { get; set; }
        public bool Reported { get; set; }
        public bool SteadyRejectReported { get; set; }
        public double LastFps { get; private set; }
        public double LastActivePercent { get; private set; }

        private double _windowStart = double.NaN;
        private int _frames;
        private readonly HashSet<long> _seconds = new();

        /// <summary>
        /// Counts one frame. Returns true when a window of <see cref="FpsOptions.SteadyWindow"/> has just closed; then
        /// <paramref name="fps"/> is its FPS if the presentation was steady enough to call it a game, else null.
        /// </summary>
        public bool Count(double timeMs, FpsOptions o, out double? fps)
        {
            fps = null;
            if (double.IsNaN(_windowStart) || timeMs < _windowStart)
            {
                _windowStart = timeMs;
                _frames = 0;
                _seconds.Clear();
            }
            _frames++;
            _seconds.Add((long)((timeMs - _windowStart) / 1000));
            var elapsed = timeMs - _windowStart;
            if (elapsed < o.SteadyWindow.TotalMilliseconds) return false;

            LastFps = _frames * 1000 / elapsed;
            LastActivePercent = 100.0 * _seconds.Count / (Math.Floor(elapsed / 1000) + 1);
            _windowStart = double.NaN;
            if (LastFps >= o.SteadyMinFps && LastActivePercent >= 80) fps = LastFps;
            return true;
        }
    }
}
