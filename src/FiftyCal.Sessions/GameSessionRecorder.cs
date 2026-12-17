using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Live;
using FiftyCal.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FiftyCal.Sessions;

/// <summary>
/// Turns the agent's 1 Hz samples and every frame from the FPS tracker into one report per game run.
/// A run starts when a game shows FPS, and ends when the game has had no FPS readings for <see cref="SessionOptions.EndAfter"/>
/// (frozen games keep reporting FPS 0 and stay in the session). Saved every minute, so a BSOD leaves an "interrupted" report.
/// </summary>
public sealed class GameSessionRecorder : IMetricSink, IFrameObserver, IFrameDetailObserver, IDisposable
{
    /// <summary>Frames of games that are not the current session are dropped after this long without frames.</summary>
    private static readonly TimeSpan HistogramIdle = TimeSpan.FromMinutes(2);

    private readonly SessionOptions _o;
    private readonly ILogger _log;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _lock = new();
    private readonly Dictionary<string, (FrameHistogram Hist, DateTimeOffset Last)> _frames = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Detailed timings per game (CPU/GPU busy, latency, pacing), same lifetime as <see cref="_frames"/>.</summary>
    private readonly Dictionary<string, FramePacingAccumulator> _details = new(StringComparer.OrdinalIgnoreCase);
    private SessionStore? _store;
    private SessionAccumulator? _active;
    private DateTimeOffset _lastSeen, _lastCheckpoint;

    public GameSessionRecorder(SessionOptions options, ILogger<GameSessionRecorder>? logger = null, Func<DateTimeOffset>? utcNow = null)
    {
        _o = options;
        _log = logger ?? (ILogger)NullLogger.Instance;
        _now = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Raised (on the agent's thread) after a report is saved: the session and its .md path.</summary>
    public event Action<GameSession, string>? SessionSaved;

    public string? DataDirectory => _store?.Root;

    /// <summary>
    /// Reads the game's graphics settings (config + driver profile) by process name, e.g. "Cyberpunk2077.exe".
    /// Called once per session on a thread-pool thread; may return null. Set by the agent.
    /// </summary>
    public Func<string, FiftyCal.Core.Games.GameGraphics?>? GraphicsProvider { get; set; }
    /// <summary>Windows/driver/BIOS/power plan/displays at the session start. Called on a thread-pool thread. Set by the agent.</summary>
    public Func<FiftyCal.Core.Inventory.SystemInventory?>? InventoryProvider { get; set; }

    /// <summary>Version of the running game by process name. Called on a thread-pool thread; may return null. Set by the agent.</summary>
    public Func<string, FiftyCal.Core.Inventory.GameVersion?>? GameVersionProvider { get; set; }

    /// <summary>Per-program activity (CPU, GPU, disk, memory, page faults) for hitch causes and the background list. Set by the agent.</summary>
    public FiftyCal.Core.Processes.IProcessActivitySource? Processes { get; set; }

    /// <summary>Pings and traffic per program while a game runs. Set by the agent.</summary>
    public FiftyCal.Core.Network.INetworkQualitySource? Network { get; set; }

    public GameSession? Current { get { lock (_lock) return _active is null ? null : Finish(_active, EndReasons.InProgress, save: false); } }

    /// <summary>Picks a writable folder and turns checkpoints left by a crash into "interrupted" reports.</summary>
    public void Start()
    {
        if (!_o.Enabled) return;
        foreach (var dir in new[] { _o.ResolvedDataDirectory, _o.ResolvedFallbackDataDirectory }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                Directory.CreateDirectory(dir);
                var probe = Path.Combine(dir, ".write-test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                _store = new SessionStore(dir);
                break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _log.LogWarning("Game sessions: {Dir} is not writable: {Error}", dir, e.Message);
            }
        }
        if (_store is null)
        {
            _log.LogError("Game sessions: no writable folder, session reports are off");
            return;
        }

        foreach (var cp in _store.LoadCheckpoints())
        {
            try
            {
                if (cp.DurationSeconds >= _o.MinDuration.TotalSeconds)
                {
                    var s = SessionAnalyzer.Analyze(cp with { EndReason = EndReasons.Interrupted, Findings = [] }, _store.LoadGame(cp.Game), _o);
                    var md = _store.Save(s);
                    _log.LogWarning("Game sessions: {Game} session from {Start} was cut off (crash or power loss); report {Path}", s.Game, s.Start, md);
                    SessionSaved?.Invoke(s, md);
                }
                _store.DeleteCheckpoint(cp.Id);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log.LogError(e, "Game sessions: could not finish checkpoint {Id}", cp.Id);
            }
        }
    }

    /// <inheritdoc />
    public void OnFrame(string processName, int processId, double frameTimeMs)
    {
        if (!_o.Enabled) return;
        lock (_lock)
        {
            var now = _now();
            if (!_frames.TryGetValue(processName, out var e))
            {
                if (_frames.Count >= 16) Trim(now);
                e = (new FrameHistogram(), now);
            }
            e.Hist.Add(frameTimeMs);
            _frames[processName] = (e.Hist, now);
        }
    }

    /// <inheritdoc />
    public void OnFrameDetail(string processName, int processId, in FrameDetail frame)
    {
        if (!_o.Enabled) return;
        lock (_lock)
        {
            if (!_details.TryGetValue(processName, out var d))
            {
                if (_details.Count >= 16) return; // Trim in OnFrame keeps this in step with _frames
                _details[processName] = d = new FramePacingAccumulator();
            }
            d.Add(frame);
        }
    }

    /// <inheritdoc />
    public ValueTask WriteAsync(MetricSample sample, CancellationToken cancellationToken)
    {
        if (!_o.Enabled || _store is null) return ValueTask.CompletedTask;
        lock (_lock)
        {
            try { Tick(sample); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log.LogError(e, "Game sessions: write failed");
            }
        }
        return ValueTask.CompletedTask;
    }

    private void Tick(MetricSample sample)
    {
        var t = sample.Timestamp.ToUniversalTime();
        var games = ReadGames(sample.Readings);
        var ctx = new TickContext(TickContext.MaxThread(sample.Readings), Processes?.Latest) { Network = Network?.Latest };

        if (_active is { } a)
        {
            var g = games.FirstOrDefault(x => string.Equals(x.Game, a.Game, StringComparison.OrdinalIgnoreCase));
            if (g.Game is not null)
            {
                a.AddTick(t, g, LiveSnapshotBuilder.Build(sample, null), ctx);
                _lastSeen = t;
            }
            else if (t - _lastSeen > _o.EndAfter)
            {
                Finish(a, EndReasons.GameClosed, save: true);
                _active = null;
            }
        }

        if (_active is null && games.FirstOrDefault(x => x.Fps > 0) is { Game: not null } start)
        {
            _active = new SessionAccumulator(start.Game, t, _o);
            _lastSeen = _lastCheckpoint = t;
            // Frames collected before the session started (ETW delay, menus) belong to it; frames of an older run do not.
            if (_frames.TryGetValue(start.Game, out var e) && t - e.Last > _o.EndAfter) { _frames.Remove(start.Game); _details.Remove(start.Game); }
            _active.AddTick(t, start, LiveSnapshotBuilder.Build(sample, null), ctx);
            _log.LogInformation("Game sessions: {Game} started", start.Game);
            CaptureGraphics(_active);
        }

        if (_active is { } run && t - _lastCheckpoint >= _o.CheckpointInterval)
        {
            _lastCheckpoint = t;
            if (run.End - run.Start >= _o.MinDuration)
                _store!.SaveCheckpoint(Finish(run, EndReasons.InProgress, save: false));
        }
    }

    /// <summary>Ends the current session (agent stopping). Safe to call more than once.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (_active is null || _store is null) return;
            try { Finish(_active, EndReasons.AgentStopped, save: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log.LogError(e, "Game sessions: write failed"); }
            _active = null;
        }
    }

    private GameSession Finish(SessionAccumulator a, string reason, bool save)
    {
        if (_frames.TryGetValue(a.Game, out var e)) a.Frames.Merge(e.Hist);
        if (_details.TryGetValue(a.Game, out var d)) a.Pacing.Merge(d);
        var raw = a.Build(reason);
        if (!save)
        {
            a.Frames.Clear();
            a.Pacing.Clear();
            return raw;
        }

        _frames.Remove(a.Game);
        _details.Remove(a.Game);
        _store!.DeleteCheckpoint(raw.Id);
        if (raw.DurationSeconds < _o.MinDuration.TotalSeconds)
        {
            _log.LogInformation("Game sessions: {Game} ran {Seconds} s, too short to save", a.Game, raw.DurationSeconds);
            return raw;
        }
        var s = SessionAnalyzer.Analyze(raw, _store.LoadGame(a.Game), _o);
        var md = _store.Save(s);
        _store.Prune(a.Game, _o.KeepPerGame);
        _log.LogInformation("Game sessions: {Game} {Minutes:0} min, avg {Fps} FPS, 1% low {Low}; report {Path}",
            s.Game, s.DurationSeconds / 60, s.Frames.AvgFps, s.Frames.Low1Fps, md);
        SessionSaved?.Invoke(s, md);
        return s;
    }

    private void CaptureGraphics(SessionAccumulator run)
    {
        if (GraphicsProvider is null && InventoryProvider is null && GameVersionProvider is null) return;
        _ = Task.Run(() =>
        {
            try { if (GraphicsProvider is { } g) run.Graphics = g(run.Game); }
            catch (Exception e) { _log.LogWarning("Game sessions: graphics settings of {Game} not read: {Error}", run.Game, e.Message); }
            try { if (InventoryProvider is { } i) run.Inventory = i(); }
            catch (Exception e) { _log.LogWarning("Game sessions: system inventory not read: {Error}", e.Message); }
            try { if (GameVersionProvider is { } v) run.Version = v(run.Game); }
            catch (Exception e) { _log.LogWarning("Game sessions: version of {Game} not read: {Error}", run.Game, e.Message); }
        });
    }

    private void Trim(DateTimeOffset now)
    {
        foreach (var (k, v) in _frames.ToList())
            if (now - v.Last > HistogramIdle && !string.Equals(k, _active?.Game, StringComparison.OrdinalIgnoreCase))
            {
                _frames.Remove(k);
                _details.Remove(k);
            }
        foreach (var k in _details.Keys.Where(k => !_frames.ContainsKey(k)).ToList()) _details.Remove(k);
    }

    /// <summary>FPS readings per game in the sample's order (the FPS tracker puts the most likely game first).</summary>
    internal static List<GameTick> ReadGames(IReadOnlyList<SensorReading> readings)
    {
        var list = new List<GameTick>();
        foreach (var r in readings)
        {
            if (r.HardwareType != "Game" || !r.Identifier.StartsWith("/fps/", StringComparison.Ordinal)) continue;
            var i = list.FindIndex(x => x.Game == r.HardwareName);
            var g = i >= 0 ? list[i] : new GameTick(r.HardwareName, null, null, null);
            var v = r.Value is { } x && float.IsFinite(x) ? (double?)x : null;
            if (r.Identifier.EndsWith("/fps", StringComparison.Ordinal)) g = g with { Fps = v };
            else if (r.Identifier.EndsWith("/low1", StringComparison.Ordinal)) g = g with { Low1Fps = v };
            else if (r.Identifier.EndsWith("/stutters", StringComparison.Ordinal)) g = g with { Stutters = v };
            else if (r.Identifier.EndsWith("/frametime-max", StringComparison.Ordinal)) g = g with { FrameTimeMaxMs = v };
            else if (r.Identifier.EndsWith("/frametime", StringComparison.Ordinal)) g = g with { AvgFrameTimeMs = v };
            if (i >= 0) list[i] = g; else list.Add(g);
        }
        return list;
    }

    public void Dispose() => Stop();
}
