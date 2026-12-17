using System.Diagnostics;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Models;
using FiftyCal.Fps.PresentMon;

namespace FiftyCal.Fps;

/// <summary>
/// Stats of one process at one moment. <see cref="Frozen"/> = the process is alive but stopped presenting frames and its
/// window is not known to be minimized or in the background. This alone does not prove a hang (loading screen, or the
/// window state is unknown when the agent runs as a service).
/// </summary>
public sealed record ProcessFrameStats(
    string ProcessName,
    int ProcessId,
    string? Runtime,
    string? PresentMode,
    WindowStats Stats,
    double SecondsSinceLastFrame,
    bool Frozen,
    bool IsPrimary,
    double? DisplayedFps = null)
{
    /// <summary>
    /// Frame generation (DLSS 4 multi frame generation, flip metering): far more frames reach the screen than the game
    /// presents. Then <see cref="WindowStats.Fps"/> is the native FPS and <see cref="DisplayedFps"/> the generated one.
    /// GUESS: 1.25× margin; without generation displayed FPS is at most the native one (V-Sync drops frames).
    /// </summary>
    public bool FrameGeneration => DisplayedFps is { } d && Stats.Fps > 0 && d > Stats.Fps * FrameGenerationRatio;

    public const double FrameGenerationRatio = 1.25;
}

/// <summary>
/// Keeps recent frame times per process and turns them into FPS, frame time, 1%/0.1% lows and stutters.
/// Thread-safe: PresentMon's reader thread calls <see cref="Add"/>, the agent tick and the overlay read.
///
/// Times are in milliseconds on one clock: by default Stopwatch (QPC) time, which is the same clock PresentMon uses
/// with --qpc_time_ms, so buffering of PresentMon's output does not distort the windows.
/// </summary>
public sealed class FrameTracker : IFrameStatsSource, IReadingContributor
{
    public const string HardwareType = "Game";

    private readonly FpsOptions _options;
    private readonly Func<double> _clockMs;
    private readonly Func<int, bool> _isAlive;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly GameClassifier _classifier;
    private readonly Func<int, WindowState> _windowState;
    private readonly Dictionary<(int Pid, string Swap), Chain> _chains = new();
    private readonly object _lock = new();
    private IFrameObserver[] _observers = [];
    private int? _primaryPid;
    private int? _frozenPrimaryPid; // the game that was primary and then stopped presenting (possible hang)

    public FrameTracker(FpsOptions options, Func<double>? clockMs = null, Func<int, bool>? isAlive = null, Func<DateTimeOffset>? utcNow = null,
        GameClassifier? classifier = null, Func<int, WindowState>? windowState = null)
    {
        _windowState = windowState ?? WindowStateProbe.Get;
        _options = options;
        _clockMs = clockMs ?? StopwatchMs;
        _isAlive = isAlive ?? IsProcessAlive;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _classifier = classifier ?? new GameClassifier(options);
    }

    public static double StopwatchMs() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    /// <summary>Current time on the tracker's clock, ms.</summary>
    public double NowMs => _clockMs();

    /// <summary>Why processes were or were not taken for games since the last call (for the agent log).</summary>
    public List<GameDecision> TakeGameDecisions() => _classifier.TakeDecisions();

    /// <summary>Adds a receiver of every game frame (game session reports). Call before capture starts.</summary>
    public void AddObserver(IFrameObserver observer)
    {
        lock (_lock) _observers = [.. _observers, observer];
    }

    /// <summary>Records one frame. <paramref name="timeMs"/> must be on the tracker's clock.</summary>
    public void Add(in FrameRecord frame, double timeMs)
    {
        if (_classifier.IsExcluded(frame.Application)) return;
        IFrameObserver[] observers;
        bool native;
        lock (_lock)
        {
            // Browsers, IDEs, Electron apps: no FPS in logs, black box or overlay.
            if (!_classifier.IsGame(frame.Application, frame.ProcessId, frame.PresentMode, frame.FrameTimeMs > 0 ? timeMs : double.NaN)) return;
            observers = _observers;
            var key = (frame.ProcessId, frame.SwapChain ?? "");
            if (!_chains.TryGetValue(key, out var chain))
                _chains[key] = chain = new Chain(frame.Application, frame.ProcessId);
            chain.Runtime = frame.Runtime ?? chain.Runtime;
            chain.PresentMode = frame.PresentMode ?? chain.PresentMode;
            chain.LastFrameMs = Math.Max(chain.LastFrameMs, timeMs);
            chain.LastArrivalMs = _clockMs();
            // With frame generation PresentMon writes one row per displayed frame; the extra rows of the same present
            // have no frame time (or repeat the same CPU start time). Only the first one is a native frame.
            native = frame.FrameTimeMs > 0 && timeMs != chain.LastNativeMs;
            if (native)
            {
                chain.LastNativeMs = timeMs;
                chain.Frames.Enqueue((timeMs, frame.FrameTimeMs));
            }
            if (frame.DisplayMs > 0) chain.Displays.Enqueue((timeMs, frame.DisplayMs));
            chain.Prune(timeMs - _options.LowsWindow.TotalMilliseconds);
        }
        if (!native) return;
        var detail = new FrameDetail(frame.FrameTimeMs, frame.CpuBusyMs, frame.GpuBusyMs, frame.DisplayLatencyMs, frame.AnimationErrorMs,
            frame.AllowsTearing, frame.SyncInterval, frame.PresentMode);
        foreach (var o in observers)
        {
            try
            {
                o.OnFrame(frame.Application, frame.ProcessId, frame.FrameTimeMs);
                if (o is IFrameDetailObserver d) d.OnFrameDetail(frame.Application, frame.ProcessId, detail);
            }
            catch (Exception) { /* an observer must never break FPS capture */ }
        }
    }

    /// <summary>All processes with recent frames (or frozen within <see cref="FpsOptions.FreezeHold"/>), most likely game first.</summary>
    public IReadOnlyList<ProcessFrameStats> Snapshot()
    {
        var now = _clockMs();
        lock (_lock)
        {
            // Windows are anchored at each chain's newest frame, not at "now": ETW delivers PresentMon's events in
            // batches (per-CPU buffers flushed about once a second), so frames arrive 1-2 s after they happened.
            // Anchoring at "now" left the 1 s window empty most of the time (FPS 0 in the overlay).
            // Silence is measured by arrival time instead.
            var stale = _options.StaleAfter.TotalMilliseconds;
            var hold = _options.FreezeHold.TotalMilliseconds;

            _classifier.Trim();

            // Busiest swap chain per process represents the process (games sometimes have a second, idle one).
            var perProcess = new Dictionary<int, (Chain Chain, int Count)>();
            foreach (var (key, chain) in _chains.ToList())
            {
                chain.Prune(chain.LastFrameMs - _options.LowsWindow.TotalMilliseconds);
                var silentMs = now - chain.LastArrivalMs;
                if (silentMs > hold || (silentMs > stale && !_isAlive(chain.Pid)))
                {
                    _chains.Remove(key);
                    if (!_chains.Keys.Any(k => k.Pid == chain.Pid)) _classifier.Forget(chain.Pid);
                    continue;
                }
                var count = chain.Frames.Count;
                if (!perProcess.TryGetValue(chain.Pid, out var top) || count > top.Count || (count == top.Count && chain.LastArrivalMs > top.Chain.LastArrivalMs))
                    perProcess[chain.Pid] = (chain, count);
            }

            var result = new List<(ProcessFrameStats Stats, double Score)>();
            foreach (var (chain, _) in perProcess.Values)
            {
                var silentMs = now - chain.LastArrivalMs;
                var statsFrom = chain.LastFrameMs - _options.StatsWindow.TotalMilliseconds;
                var recent = new List<double>();
                var lows = new List<double>(chain.Frames.Count);
                foreach (var (t, ms) in chain.Frames)
                {
                    lows.Add(ms);
                    if (t >= statsFrom) recent.Add(ms);
                }
                double displaySum = 0;
                var displayed = 0;
                foreach (var (t, ms) in chain.Displays)
                    if (t >= statsFrom) { displaySum += ms; displayed++; }
                // Displayed FPS needs a few frames; with fewer it is just noise.
                double? displayedFps = displayed >= 5 && displaySum > 0 ? 1000 * displayed / displaySum : null;
                var frozen = silentMs > stale;
                // Minimized or alt-tabbed games stop presenting on purpose: that is not a freeze, report nothing.
                if (frozen && _windowState(chain.Pid) is WindowState.Minimized or WindowState.Background) continue;
                var stats = frozen
                    // Alive but silent: FPS 0, the "frame" in progress is as long as the silence.
                    ? new WindowStats(0, 0, silentMs, silentMs, null, null, null, 0)
                    : FrameMath.Compute(recent, lows, _options.StutterFactor, _options.StutterMinExtraMs);

                // GUESS: fullscreen / independent-flip apps are almost always the game; windowed video players and browsers are composed.
                var hardware = chain.PresentMode?.StartsWith("Hardware", StringComparison.OrdinalIgnoreCase) == true;
                var score = frozen ? 0 : recent.Count * (hardware ? 2.0 : 1.0);
                result.Add((new ProcessFrameStats(chain.Name, chain.Pid, chain.Runtime, chain.PresentMode, stats, silentMs / 1000, frozen, false,
                    frozen ? null : displayedFps), score));
            }

            var frozenNow = result.FindIndex(r => r.Stats.ProcessId == _primaryPid && r.Stats.Frozen);
            if (frozenNow >= 0) _frozenPrimaryPid = _primaryPid;
            if (!result.Any(r => r.Stats.ProcessId == _frozenPrimaryPid && r.Stats.Frozen)) _frozenPrimaryPid = null;

            // Keep the current primary unless another process is clearly busier (no flicker between two similar apps).
            var current = result.FindIndex(r => r.Stats.ProcessId == _primaryPid && !r.Stats.Frozen);
            var best = result.Count == 0 ? -1 : result.IndexOf(result.MaxBy(r => r.Score));
            if (best >= 0 && result[best].Score <= 0) best = -1;
            var primary = current >= 0 && (best < 0 || result[best].Score <= result[current].Score * 1.5) ? current : best;
            if (primary >= 0)
            {
                _primaryPid = result[primary].Stats.ProcessId;
                result[primary] = (result[primary].Stats with { IsPrimary = true }, double.MaxValue);
            }
            else if (!result.Any(r => r.Stats.ProcessId == _primaryPid))
            {
                _primaryPid = null;
            }

            // "Frozen" only means something for the game the user is playing: a second process that stops presenting
            // (a launcher, a live wallpaper paused behind a fullscreen game) is not a hang and must not show as FPS 0.
            // Until a primary is known (first snapshot) nothing is dropped.
            if (_primaryPid is not null)
                result.RemoveAll(r => r.Stats.Frozen && r.Stats.ProcessId != _frozenPrimaryPid && r.Stats.ProcessId != _primaryPid);

            // The primary first, then the frozen former primary (a hang is what we want to see), then by activity.
            return result
                .OrderByDescending(r => r.Stats.IsPrimary)
                .ThenByDescending(r => r.Stats.ProcessId == _frozenPrimaryPid)
                .ThenByDescending(r => r.Score)
                .Select(r => r.Stats)
                .ToList();
        }
    }

    /// <inheritdoc />
    public FrameStats? Current
    {
        get
        {
            var p = Snapshot().FirstOrDefault(s => s.IsPrimary);
            return p is null ? null : ToFrameStats(p, _utcNow());
        }
    }

    public static FrameStats ToFrameStats(ProcessFrameStats p, DateTimeOffset now) => new(
        now,
        p.ProcessName,
        p.ProcessId,
        R(p.Stats.Fps),
        R(p.Stats.AvgFrameTimeMs),
        p.Stats.Low1PercentFps is { } l1 ? R(l1) : null,
        p.Stats.P99FrameTimeMs is { } p99 ? R(p99) : null,
        p.Stats.Low01PercentFps is { } l01 ? R(l01) : null,
        p.Stats.Stutters,
        p.PresentMode,
        p.DisplayedFps is { } d ? R(d) : null);

    /// <summary>Adds FPS readings of the top processes to the agent's sample (they then reach the metrics log and the black box).</summary>
    public void Contribute(DateTimeOffset now, List<SensorReading> readings)
    {
        var shown = 0;
        // Frozen processes count too: "FPS 0 while the game is still running" is exactly the hang signal.
        foreach (var p in Snapshot())
        {
            if (shown++ >= Math.Max(1, _options.MaxReportedProcesses)) break;
            readings.AddRange(ToReadings(p));
        }
    }

    public static IEnumerable<SensorReading> ToReadings(ProcessFrameStats p)
    {
        var id = $"/fps/{p.ProcessName.ToLowerInvariant()}";
        var s = p.Stats;
        SensorReading R(string type, string name, string idSuffix, double? value, string unit) =>
            new(HardwareType, p.ProcessName, type, name, $"{id}/{idSuffix}", value is { } v ? (float)v : null, unit);

        yield return R("Fps", "FPS", "fps", s.Fps, "FPS");
        // What reaches the screen, generated frames included (DLSS/FSR frame generation). Equal to or a bit below FPS without it.
        yield return R("Fps", "FPS displayed", "fps-displayed", p.DisplayedFps, "FPS");
        yield return R("Fps", "FPS 1% low", "low1", p.Frozen ? 0 : s.Low1PercentFps, "FPS");
        yield return R("Fps", "FPS 0.1% low", "low01", p.Frozen ? 0 : s.Low01PercentFps, "FPS");
        yield return R("FrameTime", "Frame time", "frametime", s.AvgFrameTimeMs, "ms");
        yield return R("FrameTime", "Frame time max", "frametime-max", s.MaxFrameTimeMs, "ms");
        yield return R("FrameTime", "Frame time 99th percentile", "frametime-p99", s.P99FrameTimeMs, "ms");
        yield return R("Stutter", "Stutters", "stutters", s.Stutters, "count");
    }

    private static float R(double v) => (float)Math.Round(v, 1);

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException) { return false; }      // no such process
        catch (InvalidOperationException) { return false; }
        catch (Exception) { return true; }               // access denied etc.: assume alive
    }

    private sealed class Chain(string name, int pid)
    {
        public string Name { get; } = name;
        public int Pid { get; } = pid;
        public string? Runtime { get; set; }
        public string? PresentMode { get; set; }
        public double LastFrameMs { get; set; } = double.MinValue;
        /// <summary>When the newest frame reached us (tracker clock). Frames arrive late and in batches.</summary>
        public double LastArrivalMs { get; set; } = double.MinValue;
        public double LastNativeMs { get; set; } = double.NaN;
        public Queue<(double TimeMs, double FrameMs)> Frames { get; } = new();
        /// <summary>Time between frames reaching the screen, generated frames included.</summary>
        public Queue<(double TimeMs, double DisplayMs)> Displays { get; } = new();

        public void Prune(double fromMs)
        {
            while (Frames.Count > 0 && Frames.Peek().TimeMs < fromMs) Frames.Dequeue();
            while (Displays.Count > 0 && Displays.Peek().TimeMs < fromMs) Displays.Dequeue();
        }
    }
}
