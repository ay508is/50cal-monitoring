using System.Text.Json;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Benchmark;
using FiftyCal.Core.Games;

namespace FiftyCal.Sessions;

/// <summary>
/// One benchmark: a fixed stretch of the same game scene measured frame by frame, to compare settings A/B.
/// Saved as {sessions}\_benchmarks\{game}\{id}.json.
/// </summary>
public sealed record BenchmarkRun
{
    public const string CurrentSchema = "fiftycal.benchmark/1";

    public string Schema { get; init; } = CurrentSchema;
    public string Id { get; init; } = "";
    public string Game { get; init; } = "";
    public DateTimeOffset Start { get; init; }
    public double DurationSeconds { get; init; }
    /// <summary>timer | manual | game-closed.</summary>
    public string StopReason { get; init; } = "timer";
    public FrameSummary Frames { get; init; } = new();
    public FramePacing? FramePacing { get; init; }
    /// <summary>Graphics settings during the run (game config + driver profile).</summary>
    public GameGraphics? Graphics { get; init; }
    public string? GpuDriver { get; init; }
}

/// <summary>
/// Records benchmarks for the overlay hotkey: start → every frame of the running game for <see cref="Duration"/> (or until
/// stopped) → saved run with FPS, lows, stutters, frame pacing and the graphics settings. Thread-safe.
/// </summary>
public sealed class BenchmarkRecorder : IFrameObserver, IFrameDetailObserver
{
    public static readonly TimeSpan MinDuration = TimeSpan.FromSeconds(10);

    private readonly object _lock = new();
    private readonly Func<string?> _currentGame;
    private readonly Func<DateTimeOffset> _now;
    private readonly string _root;
    private Run? _run;
    private BenchmarkStatus _last = new();

    /// <param name="root">Session data folder; benchmarks go to root\_benchmarks.</param>
    /// <param name="currentGame">Process name of the game being played now ("Game.exe") or null.</param>
    public BenchmarkRecorder(string root, Func<string?> currentGame, Func<DateTimeOffset>? utcNow = null)
    {
        _root = Path.Combine(root, "_benchmarks");
        _currentGame = currentGame;
        _now = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(60);
    /// <summary>Graphics settings by process name; called on a thread-pool thread at the start. Set by the agent.</summary>
    public Func<string, GameGraphics?>? GraphicsProvider { get; set; }
    public Func<string?>? GpuDriverProvider { get; set; }
    /// <summary>Raised after a run is saved (on the caller's thread).</summary>
    public event Action<BenchmarkRun, string>? Saved;

    private sealed class Run(string game, DateTimeOffset start)
    {
        public string Game { get; } = game;
        public DateTimeOffset Start { get; } = start;
        public FrameHistogram Frames { get; } = new();
        public FramePacingAccumulator Pacing { get; } = new();
        public volatile GameGraphics? Graphics;
        public volatile string? Driver;
    }

    public BenchmarkStatus Handle(BenchmarkRequest request) => request.Op switch
    {
        BenchmarkProtocol.Toggle => Toggle(),
        _ => Status(),
    };

    public BenchmarkStatus Toggle()
    {
        lock (_lock)
        {
            if (_run is not null) return Finish("manual");
            var game = _currentGame();
            if (game is null)
                return _last = new BenchmarkStatus { State = BenchmarkProtocol.Error, ErrorCode = "no-game", Error = "No game is running (no FPS from a game)." };
            var run = _run = new Run(game, _now());
            if (GraphicsProvider is not null || GpuDriverProvider is not null)
                _ = Task.Run(() =>
                {
                    try { if (GraphicsProvider is { } g) run.Graphics = g(game); } catch (Exception) { }
                    try { if (GpuDriverProvider is { } d) run.Driver = d(); } catch (Exception) { }
                });
            return Status();
        }
    }

    public BenchmarkStatus Status()
    {
        lock (_lock)
        {
            if (_run is not { } r) return _last;
            var elapsed = (_now() - r.Start).TotalSeconds;
            return new BenchmarkStatus
            {
                State = BenchmarkProtocol.Running, Game = r.Game, ElapsedSeconds = Math.Round(elapsed, 1), DurationSeconds = Duration.TotalSeconds,
                AvgFps = r.Frames.AvgFps is { } a ? Math.Round(a, 1) : null,
            };
        }
    }

    /// <summary>Called every second by the agent: stops at the time limit or when the game is gone.</summary>
    public void Tick()
    {
        lock (_lock)
        {
            if (_run is not { } r) return;
            if (_now() - r.Start >= Duration) Finish("timer");
            else if (!string.Equals(_currentGame(), r.Game, StringComparison.OrdinalIgnoreCase)) Finish("game-closed");
        }
    }

    public void OnFrame(string processName, int processId, double frameTimeMs)
    {
        lock (_lock)
            if (_run is { } r && string.Equals(processName, r.Game, StringComparison.OrdinalIgnoreCase)) r.Frames.Add(frameTimeMs);
    }

    public void OnFrameDetail(string processName, int processId, in FrameDetail frame)
    {
        lock (_lock)
            if (_run is { } r && string.Equals(processName, r.Game, StringComparison.OrdinalIgnoreCase)) r.Pacing.Add(frame);
    }

    private BenchmarkStatus Finish(string reason)
    {
        var r = _run!;
        _run = null;
        var end = _now();
        var seconds = (end - r.Start).TotalSeconds;
        if (seconds < MinDuration.TotalSeconds || r.Frames.Count < 100)
            return _last = new BenchmarkStatus
            {
                State = BenchmarkProtocol.Error, Game = r.Game, ElapsedSeconds = Math.Round(seconds, 1), ErrorCode = "too-short",
                Error = $"Too short to compare: {seconds:0} s, {r.Frames.Count} frames (need {MinDuration.TotalSeconds:0} s and 100 frames).",
            };

        var median = r.Frames.Percentile(0.5)!.Value;
        var p99 = r.Frames.Percentile(0.99);
        var p999 = r.Frames.Count >= 1000 ? r.Frames.Percentile(0.999) : null;
        var stutters = r.Frames.CountAbove(Math.Max(median * 2, median + 8));
        var run = new BenchmarkRun
        {
            Id = r.Start.UtcDateTime.ToString("yyyyMMdd-HHmmss") + "-" + SessionStore.SafeName(r.Game),
            Game = r.Game, Start = r.Start, DurationSeconds = Math.Round(seconds, 1), StopReason = reason,
            Frames = new FrameSummary
            {
                Frames = r.Frames.Count, AvgFps = Math.Round(r.Frames.AvgFps!.Value, 1),
                Low1Fps = p99 is > 0 ? Math.Round(1000 / p99.Value, 1) : null, Low01Fps = p999 is > 0 ? Math.Round(1000 / p999.Value, 1) : null,
                MedianFrameTimeMs = Math.Round(median, 2), P99FrameTimeMs = p99 is { } p ? Math.Round(p, 2) : null, MaxFrameTimeMs = Math.Round(r.Frames.MaxMs, 1),
                Stutters = stutters, StuttersPerMinute = Math.Round(stutters / (seconds / 60), 1), Hitches100Ms = r.Frames.CountAbove(100),
            },
            FramePacing = r.Pacing.Build(null),
            Graphics = r.Graphics,
            GpuDriver = r.Driver,
        };
        var previous = Load(_root, r.Game).FirstOrDefault();
        string path;
        try { path = Save(run); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return _last = new BenchmarkStatus { State = BenchmarkProtocol.Error, Game = r.Game, ErrorCode = "io", Error = e.Message };
        }
        Saved?.Invoke(run, path);
        return _last = new BenchmarkStatus
        {
            State = BenchmarkProtocol.Done, Game = r.Game, Id = run.Id, ElapsedSeconds = run.DurationSeconds, DurationSeconds = Duration.TotalSeconds,
            AvgFps = run.Frames.AvgFps, Low1Fps = run.Frames.Low1Fps,
            AvgFpsChangePercent = previous?.Frames.AvgFps is { } pa && pa > 0 ? Math.Round((run.Frames.AvgFps!.Value / pa - 1) * 100, 1) : null,
        };
    }

    private string Save(BenchmarkRun run)
    {
        var dir = Path.Combine(_root, SessionStore.SafeName(run.Game));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, run.Id + ".json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(run, GameSession.Json));
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    /// <summary>Benchmarks of a game under a session data folder's _benchmarks, newest first.</summary>
    public static List<BenchmarkRun> Load(string benchmarksRoot, string game)
    {
        var list = new List<BenchmarkRun>();
        var dir = Path.Combine(benchmarksRoot, SessionStore.SafeName(game));
        if (!Directory.Exists(dir)) return list;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.json"))
            {
                try
                {
                    if (JsonSerializer.Deserialize<BenchmarkRun>(File.ReadAllText(f), GameSession.Json) is { Schema: BenchmarkRun.CurrentSchema } b) list.Add(b);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list.OrderByDescending(b => b.Start).ToList();
    }

    /// <summary>Benchmarks of a game in all session data folders (Bullet Monitor reads the service's folder).</summary>
    public static List<BenchmarkRun> LoadAll(IEnumerable<string> sessionRoots, string game) =>
        sessionRoots.SelectMany(r => Load(Path.Combine(r, "_benchmarks"), game)).GroupBy(b => b.Id).Select(g => g.First())
            .OrderByDescending(b => b.Start).ToList();
}
