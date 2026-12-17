using System.Text.Json;
using FiftyCal.Core.Models;
using FiftyCal.Sessions;

namespace FiftyCal.Sessions.Tests;

public sealed class SessionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fiftycal-sessions-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 18, 0, 0, TimeSpan.Zero);
    private DateTimeOffset _now = T0;

    private SessionOptions Options() => new() { DataDirectory = _dir, FallbackDataDirectory = _dir };

    internal static MetricSample Sample(DateTimeOffset t, string? game, float? fps, float cpuTemp = 80, float cpuClock = 4600,
        float gpuTemp = 75, float gpuClock = 2200, float gpuLoad = 95, float vramMb = 6000, float stutters = 0)
    {
        var r = new List<SensorReading>
        {
            new("Cpu", "AMD Ryzen 9 8940HX", "Load", "CPU Total", "/cpu/load/0", 45, "%"),
            new("Cpu", "AMD Ryzen 9 8940HX", "Temperature", "Core (Tctl/Tdie)", "/cpu/temp/0", cpuTemp, "°C"),
            new("Cpu", "AMD Ryzen 9 8940HX", "Clock", "Cores (Average)", "/cpu/clock/avg", cpuClock, "MHz"),
            new("GpuNvidia", "RTX 5070 Laptop", "Load", "GPU Core", "/gpu/load/0", gpuLoad, "%"),
            new("GpuNvidia", "RTX 5070 Laptop", "Temperature", "GPU Core", "/gpu/temp/0", gpuTemp, "°C"),
            new("GpuNvidia", "RTX 5070 Laptop", "Clock", "GPU Core", "/gpu/clock/0", gpuClock, "MHz"),
            new("GpuNvidia", "RTX 5070 Laptop", "SmallData", "GPU Memory Used", "/gpu/smalldata/1", vramMb, "MB"),
            new("GpuNvidia", "RTX 5070 Laptop", "SmallData", "GPU Memory Total", "/gpu/smalldata/2", 8151, "MB"),
            new("Memory", "Generic Memory", "Data", "Memory Used", "/ram/data/0", 18, "GB"),
            new("Memory", "Generic Memory", "Data", "Memory Available", "/ram/data/1", 13, "GB"),
        };
        if (game is not null)
        {
            var id = "/fps/" + game.ToLowerInvariant();
            r.Add(new("Game", game, "Fps", "FPS", id + "/fps", fps, "FPS"));
            r.Add(new("Game", game, "Fps", "FPS 1% low", id + "/low1", fps * 0.7f, "FPS"));
            r.Add(new("Game", game, "Stutter", "Stutters", id + "/stutters", stutters, "count"));
        }
        return new MetricSample(t, r);
    }

    /// <summary>Plays <paramref name="seconds"/> of a game at ~fps, with frames fed like PresentMon would.</summary>
    private void Play(GameSessionRecorder rec, string game, int seconds, double fps, Func<int, (float CpuTemp, float CpuClock)>? cpu = null, int hitchEvery = 0)
    {
        for (var i = 0; i < seconds; i++)
        {
            _now = _now.AddSeconds(1);
            var n = (int)fps;
            for (var k = 0; k < n; k++)
                rec.OnFrame(game, 100, hitchEvery > 0 && (i * n + k) % hitchEvery == 0 ? 120 : 1000 / fps);
            var (ct, cc) = cpu?.Invoke(i) ?? (80f, 4600f);
            Write(rec, Sample(_now, game, (float)fps, ct, cc));
        }
    }

    private static void Write(GameSessionRecorder rec, MetricSample sample) => rec.WriteAsync(sample, default).AsTask().GetAwaiter().GetResult();

    private void Idle(GameSessionRecorder rec, int seconds)
    {
        for (var i = 0; i < seconds; i++)
        {
            _now = _now.AddSeconds(1);
            Write(rec, Sample(_now, null, null));
        }
    }

    private GameSessionRecorder Recorder()
    {
        var rec = new GameSessionRecorder(Options(), utcNow: () => _now);
        rec.Start();
        return rec;
    }

    [Fact]
    public void Histogram_percentiles_match_exact_values()
    {
        var h = new FrameHistogram();
        var all = new List<double>();
        var rnd = new Random(1);
        for (var i = 0; i < 10_000; i++)
        {
            var ms = 6 + rnd.NextDouble() * 4 + (i % 200 == 0 ? 30 : 0) + (i == 5000 ? 400 : 0);
            h.Add(ms);
            all.Add(ms);
        }
        all.Sort();
        double Exact(double p) => all[(int)Math.Ceiling(p * all.Count) - 1];
        Assert.InRange(h.Percentile(0.5)!.Value, Exact(0.5) - 0.1, Exact(0.5) + 0.1);
        Assert.InRange(h.Percentile(0.99)!.Value, Exact(0.99) - 0.1, Exact(0.99) + 0.1);
        Assert.Equal(all[^1], h.Percentile(1.0)!.Value, 6);
        Assert.Equal(all.Count(x => x > 30), h.CountAbove(30));
        Assert.Equal(all.Count * 1000 / all.Sum(), h.AvgFps!.Value, 3);
    }

    [Fact]
    public void Game_run_becomes_a_report_with_lows_and_files()
    {
        var rec = Recorder();
        GameSession? saved = null;
        rec.SessionSaved += (s, _) => saved = s;
        Idle(rec, 5);
        Play(rec, "Game.exe", 120, 100, hitchEvery: 500);
        Assert.Null(saved);
        Idle(rec, 25); // past EndAfter (20 s)

        Assert.NotNull(saved);
        var s = saved!;
        Assert.Equal("Game.exe", s.Game);
        Assert.Equal(EndReasons.GameClosed, s.EndReason);
        Assert.InRange(s.DurationSeconds, 118, 120);
        Assert.Equal("frames", s.Frames.Source);
        Assert.Equal(12_000, s.Frames.Frames);
        Assert.InRange(s.Frames.AvgFps!.Value, 90, 100);
        Assert.InRange(s.Frames.Low1Fps!.Value, 99, 101); // 24 hitches in 12 000 frames = 0.2% < 1%
        Assert.InRange(s.Frames.Low01Fps!.Value, 8, 9);   // 1000 / 120 ms
        Assert.Equal(24, s.Frames.Hitches100Ms);
        Assert.Equal("AMD Ryzen 9 8940HX", s.CpuName);
        Assert.Null(s.Comparison);
        Assert.Contains(s.Findings, f => f.Code == "gpu-bound");

        var dir = Path.Combine(_dir, "Game");
        Assert.True(File.Exists(Path.Combine(dir, s.Id + ".json")));
        var md = File.ReadAllText(Path.Combine(dir, s.Id + ".md"));
        Assert.Contains("## Findings", md);
        Assert.Contains("## For the AI", md);
        Assert.Contains("| Average FPS |", md);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_dir, SessionStore.ActiveFolder)));

        var roundTrip = JsonSerializer.Deserialize<GameSession>(File.ReadAllText(Path.Combine(dir, s.Id + ".json")), GameSession.Json)!;
        Assert.Equal(s.Frames.Low1Fps, roundTrip.Frames.Low1Fps);
        Assert.Single(SessionStore.Scan([_dir]));
    }

    [Fact]
    public void Short_runs_are_not_saved()
    {
        var rec = Recorder();
        Play(rec, "Launcher.exe", 30, 60);
        Idle(rec, 25);
        Assert.Empty(SessionStore.Scan([_dir]));
    }

    [Fact]
    public void Thermal_throttling_and_slowdown_vs_previous_runs_are_explained()
    {
        var rec = Recorder();
        // Three normal runs.
        for (var run = 0; run < 3; run++)
        {
            Play(rec, "Game.exe", 120, 100);
            Idle(rec, 25);
        }
        // Hot run: CPU at 100 °C half the time with clocks down 25 %, FPS lower.
        GameSession? hot = null;
        rec.SessionSaved += (s, _) => hot = s;
        Play(rec, "Game.exe", 120, 80, i => i % 2 == 0 ? (100f, 3450f) : (80f, 4600f));
        Idle(rec, 25);

        Assert.NotNull(hot);
        var c = hot!.Comparison!;
        Assert.Equal(3, c.PreviousRuns);
        Assert.InRange(c.AvgFpsChangePercent!.Value, -21, -19);
        var codes = hot.Findings.Select(f => f.Code).ToList();
        Assert.Contains("cpu-thermal-throttling", codes);
        Assert.Contains("slower-than-before", codes);
        var slower = hot.Findings.Single(f => f.Code == "slower-than-before");
        Assert.Contains("CPU max temperature 100", slower.Text);
        Assert.Contains("CPU clock", slower.Text);
        Assert.All(hot.Findings, f => Assert.False(string.IsNullOrWhiteSpace(f.TextRu)));
        Assert.Equal(4, SessionStore.Scan([_dir]).Count);
    }

    [Fact]
    public void Hot_seconds_are_counted_when_the_cpu_clock_is_unknown()
    {
        // Some CPUs (Intel hybrid P/E cores) give no clock the monitor can use: the heat must still be counted.
        var rec = Recorder();
        GameSession? s = null;
        rec.SessionSaved += (x, _) => s = x;
        for (var i = 0; i < 120; i++)
        {
            _now = _now.AddSeconds(1);
            for (var k = 0; k < 60; k++) rec.OnFrame("Game.exe", 100, 1000 / 60.0);
            var sample = Sample(_now, "Game.exe", 60, cpuTemp: i % 2 == 0 ? 99 : 85);
            Write(rec, sample with { Readings = sample.Readings.Where(r => r.SensorType != "Clock" || r.HardwareType != "Cpu").ToList() });
        }
        Idle(rec, 25);

        Assert.NotNull(s);
        Assert.Equal(60, s!.Hardware.CpuHotSeconds);
        var hot = s.Findings.Single(f => f.Code == "cpu-hot");
        Assert.Contains("60 s", hot.Text);
        Assert.Contains("clock was not recorded", hot.Text);
    }

    [Fact]
    public void Freeze_keeps_the_session_and_is_reported()
    {
        var rec = Recorder();
        GameSession? saved = null;
        rec.SessionSaved += (s, _) => saved = s;
        Play(rec, "Game.exe", 90, 60);
        // Game alive but no frames: FPS tracker reports 0 for up to a minute.
        for (var i = 0; i < 12; i++)
        {
            _now = _now.AddSeconds(1);
            Write(rec, Sample(_now, "Game.exe", 0));
        }
        Play(rec, "Game.exe", 30, 60);
        rec.Stop();

        Assert.NotNull(saved);
        Assert.Equal(EndReasons.AgentStopped, saved!.EndReason);
        Assert.Equal(12, saved.Frames.LongestFreezeSeconds);
        Assert.Contains(saved.Findings, f => f.Code == "freeze");
    }

    [Fact]
    public void Checkpoint_left_by_a_crash_becomes_an_interrupted_report()
    {
        var rec = Recorder();
        Play(rec, "Game.exe", 150, 100); // checkpoints at 60 s and 120 s
        Assert.Single(Directory.EnumerateFiles(Path.Combine(_dir, SessionStore.ActiveFolder)));
        // In-progress run is visible to Bullet Monitor.
        Assert.True(SessionStore.Scan([_dir]).Single().IsInProgress);

        // BSOD: the agent never calls Stop. Next boot:
        var after = new GameSessionRecorder(Options(), utcNow: () => _now);
        GameSession? saved = null;
        after.SessionSaved += (s, _) => saved = s;
        after.Start();

        Assert.NotNull(saved);
        Assert.Equal(EndReasons.Interrupted, saved!.EndReason);
        Assert.Equal("critical", saved.Findings[0].Severity);
        Assert.Equal("ended-unexpectedly", saved.Findings[0].Code);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_dir, SessionStore.ActiveFolder)));
        Assert.False(SessionStore.Scan([_dir]).Single().IsInProgress);
    }

    [Fact]
    public void Without_frame_feed_uses_per_second_values()
    {
        var rec = Recorder();
        for (var i = 0; i < 90; i++)
        {
            _now = _now.AddSeconds(1);
            Write(rec, Sample(_now, "Game.exe", 60, stutters: 1));
        }
        GameSession? saved = null;
        rec.SessionSaved += (s, _) => saved = s;
        rec.Stop();
        Assert.Equal("per-second", saved!.Frames.Source);
        Assert.Equal(60, saved.Frames.AvgFps);
        Assert.Equal(42, saved.Frames.Low1Fps);
        Assert.Equal(90, saved.Frames.Stutters);
    }

    [Fact]
    public void Other_game_does_not_end_or_mix_into_the_session()
    {
        var rec = Recorder();
        GameSession? saved = null;
        rec.SessionSaved += (s, _) => saved = s;
        Play(rec, "Game.exe", 70, 100);
        for (var i = 0; i < 200; i++) rec.OnFrame("Other.exe", 7, 5);
        Play(rec, "Game.exe", 10, 100);
        rec.Stop();
        Assert.Equal(8_000, saved!.Frames.Frames);
    }

    [Fact]
    public void Prune_keeps_newest()
    {
        var store = new SessionStore(_dir);
        for (var i = 0; i < 5; i++)
            store.Save(new GameSession { Id = $"2026121{i}-120000-Game", Game = "Game.exe", Start = T0.AddDays(i), End = T0.AddDays(i).AddHours(1) });
        store.Prune("Game.exe", 2);
        Assert.Equal(["20261214-120000-Game", "20261213-120000-Game"], store.LoadGame("Game.exe").Select(s => s.Id));
        Assert.Equal(2, Directory.EnumerateFiles(store.GameFolder("Game.exe"), "*.md").Count());
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Driver_and_game_updates_since_the_previous_run_are_a_finding()
    {
        var rec = Recorder();
        var driver = "32.0.15.6614";
        var build = "100";
        rec.InventoryProvider = () => new FiftyCal.Core.Inventory.SystemInventory
        {
            Windows = "Windows 11 Home 24H2", WindowsBuild = "26100.2605",
            Gpus = [new("NVIDIA GeForce RTX 5070 Laptop GPU", driver, null)], PowerPlan = "Balanced",
        };
        rec.GameVersionProvider = _ => new FiftyCal.Core.Inventory.GameVersion { Exe = "Game.exe", Launcher = "Steam", BuildId = build };
        var saved = new List<(GameSession S, string Md)>();
        rec.SessionSaved += (s, md) => saved.Add((s, md));

        Play(rec, "Game.exe", 3, 100);
        SpinWait.SpinUntil(() => rec.Current?.GameVersion is not null, 2000);
        Play(rec, "Game.exe", 90, 100);
        Idle(rec, 25);
        driver = "32.0.15.7216";
        build = "101";
        Play(rec, "Game.exe", 3, 80);
        SpinWait.SpinUntil(() => rec.Current?.GameVersion?.BuildId == "101", 2000);
        Play(rec, "Game.exe", 90, 80);
        rec.Stop();

        Assert.Equal(2, saved.Count);
        Assert.DoesNotContain(saved[0].S.Findings, f => f.Code is "system-changed" or "game-updated");
        var f = saved[1].S.Findings.Single(x => x.Code == "game-updated");
        Assert.Equal("warning", f.Severity); // FPS fell by 20%
        Assert.Contains("GPU driver (NVIDIA GeForce RTX 5070 Laptop GPU): 566.14 → 572.16", f.Text);
        Assert.Contains("драйвер видеокарты: 566.14 → 572.16", f.TextRu);
        Assert.Contains("версия игры: Steam build 100 → Steam build 101", f.TextRu);
        Assert.Contains("Средний FPS 100 → 80 (-20%)", f.TextRu);
        Assert.Contains(saved[1].S.Findings, x => x.Code == "slower-than-before" && x.Text.Contains("566.14 → 572.16"));
        var md = File.ReadAllText(saved[1].Md);
        Assert.Contains("## System at session start", md);
        Assert.Contains("- **GPU driver:** NVIDIA GeForce RTX 5070 Laptop GPU 572.16", md);
        Assert.Contains("- **Changed since the previous run:** GPU driver", md);
        Assert.Equal(2, saved[1].S.ChangesSincePrevious!.Count);
    }

    [Fact]
    public void Graphics_settings_go_into_the_report_and_changes_between_runs_are_a_finding()
    {
        var rec = Recorder();
        var shadows = "3 (Epic)";
        rec.GraphicsProvider = game => new FiftyCal.Core.Games.GameGraphics
        {
            Engine = "Unreal Engine", ConfigFile = @"%USERPROFILE%\AppData\Local\G\Saved\Config\Windows\GameUserSettings.ini",
            Settings = [new("Shadows", shadows)], DriverProfile = "50cal - Game",
            DriverSettings = [new("Max frame rate", "141 FPS (game profile, set by 50cal)")],
        };
        var saved = new List<(GameSession S, string Md)>();
        rec.SessionSaved += (s, md) => saved.Add((s, md));

        Play(rec, "Game.exe", 3, 60);
        SpinWait.SpinUntil(() => rec.Current?.Graphics is not null, 2000); // read on the thread pool
        Play(rec, "Game.exe", 90, 60);
        Idle(rec, 25);
        shadows = "1 (Medium)";
        Play(rec, "Game.exe", 3, 60);
        SpinWait.SpinUntil(() => rec.Current?.Graphics?.Settings[0].Value == "1 (Medium)", 2000);
        Play(rec, "Game.exe", 90, 60);
        rec.Stop();

        Assert.Equal(2, saved.Count);
        Assert.Equal("3 (Epic)", saved[0].S.Graphics!.Settings[0].Value);
        var md = File.ReadAllText(saved[0].Md);
        Assert.Contains("## Graphics settings at session start", md);
        Assert.Contains("| Shadows | 3 (Epic) |", md);
        Assert.Contains("Driver: Max frame rate = 141 FPS", md);
        var changed = saved[1].S.Findings.Single(f => f.Code == "graphics-settings-changed");
        Assert.Contains("Shadows: 3 (Epic) → 1 (Medium)", changed.Text);
        Assert.Contains("Shadows: 3 (Epic) → 1 (Medium)", changed.TextRu);
        Assert.DoesNotContain(saved[0].S.Findings, f => f.Code == "graphics-settings-changed");
        // Round trip through the json file keeps the settings (the black box reads them from there).
        Assert.Equal("50cal - Game", SessionStore.Scan([_dir]).OrderBy(x => x.Start).First().Graphics!.DriverProfile);
    }

    [Fact]
    public void Graphics_changes_ignore_where_a_driver_value_comes_from()
    {
        var a = new FiftyCal.Core.Games.GameGraphics { DriverSettings = [new("Max frame rate", "141 FPS (game profile, set by 50cal)")] };
        var b = new FiftyCal.Core.Games.GameGraphics { DriverSettings = [new("Max frame rate", "141 FPS (game profile)"), new("Vertical sync", "Fast (global)")] };
        Assert.Equal(["Driver: Vertical sync: default → Fast"], SessionAnalyzer.GraphicsChanges(a, b));
        Assert.Equal(["Driver: Vertical sync: Fast → default"], SessionAnalyzer.GraphicsChanges(b, a));
        Assert.Empty(SessionAnalyzer.GraphicsChanges(null, b));
    }

    [Fact]
    public void Frame_pacing_shows_cpu_bound_frames_and_fps_above_the_refresh_rate()
    {
        var rec = Recorder();
        rec.InventoryProvider = () => new FiftyCal.Core.Inventory.SystemInventory { Displays = [new("\\\\.\\DISPLAY1", 2560, 1600, 165, true)] };
        var saved = new List<(GameSession S, string Md)>();
        rec.SessionSaved += (s, md) => saved.Add((s, md));
        Play(rec, "Game.exe", 2, 200);
        SpinWait.SpinUntil(() => rec.Current?.Inventory is not null, 2000);
        for (var i = 0; i < 90; i++)
        {
            _now = _now.AddSeconds(1);
            for (var k = 0; k < 200; k++)
            {
                rec.OnFrame("Game.exe", 100, 5);
                // CPU busy 4.6 of 5 ms, GPU 2.5 ms, V-Sync off, tearing allowed, every 5th frame off the animation timing by 3 ms
                rec.OnFrameDetail("Game.exe", 100, new FiftyCal.Core.Abstractions.FrameDetail(5, 4.6, 2.5, 18, k % 5 == 0 ? 3 : 0.2, true, 0, "Hardware: Independent Flip"));
            }
            Write(rec, Sample(_now, "Game.exe", 200));
        }
        rec.Stop();

        var p = saved.Single().S.FramePacing!;
        Assert.Equal(165, p.RefreshHz);
        Assert.Equal("Hardware: Independent Flip", p.PresentMode);
        Assert.Equal(1, p.CpuLimitedShare);
        Assert.Equal(0, p.GpuLimitedShare);
        Assert.Equal(0, p.VSyncShare);
        Assert.Equal(1, p.TearingShare);
        Assert.Equal(18, p.AvgLatencyMs);
        Assert.Equal(19, p.P95LatencyMs);
        Assert.Equal(0.2, p.PacingErrorShare);
        Assert.Equal(1, p.AboveRefreshShare);
        var f = saved[0].S.Findings;
        Assert.Contains(f, x => x.Code == "frame-budget-cpu" && x.TextRu.Contains("Упор в процессор: в 100% кадров"));
        Assert.Contains(f, x => x.Code == "fps-above-refresh" && x.TextRu.Contains("около 162"));
        Assert.Contains(f, x => x.Code == "pacing-uneven" && x.Severity == "info");
        Assert.DoesNotContain(f, x => x.Code is "high-latency" or "vsync-judder" or "frame-budget-gpu");
        var md = File.ReadAllText(saved[0].Md);
        Assert.Contains("## Frame pacing and display", md);
        Assert.Contains("Limited by: GPU 0%, CPU 100%", md);
        var json = JsonSerializer.Serialize(saved[0].S, GameSession.Json);
        Assert.Contains("\"cpuLimitedShare\": 1", json);
    }

    [Fact]
    public void Vsync_below_the_refresh_rate_is_judder()
    {
        var acc = new FramePacingAccumulator();
        for (var i = 0; i < 1000; i++) acc.Add(new FiftyCal.Core.Abstractions.FrameDetail(1000 / 45.0, 8, 21, 70, 0.5, false, 1, "Composed: Flip"));
        var p = acc.Build(60)!;
        Assert.Equal(1, p.VSyncShare);
        Assert.Equal(1, p.GpuLimitedShare);
        Assert.Equal(0, p.AboveRefreshShare);
        var s = new GameSession { Id = "x", Game = "G.exe", DurationSeconds = 600, Frames = new FrameSummary { AvgFps = 45 }, FramePacing = p };
        var f = SessionAnalyzer.Analyze(s, [], Options()).Findings;
        Assert.Contains(f, x => x.Code == "vsync-judder" && x.Severity == "warning" && x.Text.Contains("cap FPS at 30"));
        Assert.Contains(f, x => x.Code == "high-latency" && x.Severity == "info");
        Assert.Contains(f, x => x.Code == "frame-budget-gpu");
        Assert.Null(new FramePacingAccumulator().Build(60));
    }
}
