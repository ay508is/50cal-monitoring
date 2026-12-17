using FiftyCal.Core.Models;
using FiftyCal.Core.Processes;

namespace FiftyCal.Sessions.Tests;

public sealed class HitchTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fiftycal-hitch-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset T0 = new(2026, 12, 17, 18, 0, 0, TimeSpan.Zero);
    private DateTimeOffset _now = T0;
    private const string Game = "Game.exe";

    private sealed class FakeProcesses : IProcessActivitySource
    {
        public ProcessActivitySnapshot? Latest { get; set; }
    }

    private static ProcessUsage U(string name, double cpu, double io = 0, double gpu = 0, double priv = 300, double faults = 0, double read = 0) =>
        new(name, 1, cpu, gpu, read > 0 ? read : io, 0, faults, priv, priv);

    private (GameSessionRecorder Rec, FakeProcesses Procs) Recorder()
    {
        var procs = new FakeProcesses();
        var rec = new GameSessionRecorder(new SessionOptions { DataDirectory = _dir, FallbackDataDirectory = _dir }, utcNow: () => _now) { Processes = procs };
        rec.Start();
        return (rec, procs);
    }

    private void Tick(GameSessionRecorder rec, FakeProcesses procs, float frameMax, float vramMb = 6000, IEnumerable<ProcessUsage>? others = null,
        double gamePrivMb = 5000, float cpuClock = 4600, double faults = 20, double driverTime = 1)
    {
        _now = _now.AddSeconds(1);
        for (var k = 0; k < 60; k++) rec.OnFrame(Game, 100, 16.7);
        var list = new List<ProcessUsage> { U(Game, 30, gpu: 90, priv: gamePrivMb, read: 2), U("chrome.exe", 1, priv: 900) };
        if (others is not null) list.AddRange(others);
        procs.Latest = new ProcessActivitySnapshot(_now, 1, 16, list, faults) { DriverTimeMaxCorePercent = driverTime };
        var s = SessionTests.Sample(_now, Game, 60, vramMb: vramMb, cpuClock: cpuClock);
        var r = s.Readings.ToList();
        var id = "/fps/" + Game.ToLowerInvariant();
        r.Add(new SensorReading("Game", Game, "FrameTime", "Frame time", id + "/frametime", 16.7f, "ms"));
        r.Add(new SensorReading("Game", Game, "FrameTime", "Frame time max", id + "/frametime-max", frameMax, "ms"));
        r.Add(new SensorReading("Cpu", "AMD Ryzen 9 8940HX", "Load", "CPU Core #3 Thread #1", "/cpu/load/7", 55, "%"));
        rec.WriteAsync(new MetricSample(_now, r), default).AsTask().GetAwaiter().GetResult();
    }

    private void Gap(GameSessionRecorder rec)
    {
        for (var i = 0; i < 30; i++)
        {
            _now = _now.AddSeconds(1);
            rec.WriteAsync(SessionTests.Sample(_now, null, null), default).AsTask().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void Each_hitch_gets_causes_with_evidence()
    {
        var (rec, procs) = Recorder();
        GameSession? saved = null;
        rec.SessionSaved += (s, _) => saved = s;

        var vramHitches = new[] { 70, 130, 170 };
        for (var i = 0; i < 200; i++)
        {
            var vramFull = vramHitches.Any(h => i >= h - 2 && i <= h);
            var defender = i is >= 98 and <= 100;
            Tick(rec, procs,
                frameMax: vramHitches.Contains(i) || i == 100 ? 160 : 20,
                vramMb: vramFull ? 8050 : 6000,
                others: defender ? [U("MsMpEng.exe", 35, io: 90)] : [U("MsMpEng.exe", 0.2)]);
        }
        Gap(rec);

        Assert.NotNull(saved);
        var h = saved!.Hitches!;
        Assert.Equal(4, h.Episodes);
        Assert.Equal(new HitchCauseCount(HitchCodes.VramFull, 3), h.PrimaryCauses[0]);
        var bg = h.Events.Single(e => e.Causes.Any(c => c.Code == HitchCodes.BackgroundProcess));
        Assert.Equal(HitchCodes.BackgroundProcess, bg.Causes[0].Code);
        Assert.Equal("MsMpEng.exe", bg.Causes[0].Process);
        Assert.Contains("CPU 35%", bg.Causes[0].Evidence);
        Assert.All(h.Events, e => Assert.Equal(160, e.WorstFrameMs));

        Assert.Contains(saved.Findings, f => f.Code == "hitch-causes" && f.TextRu.Contains("переполнение видеопамяти ×3"));
        var defenderRow = saved.BackgroundProcesses!.Single(p => p.Name == "MsMpEng.exe");
        Assert.Equal(1, defenderRow.Hitches);
        Assert.Equal(35, defenderRow.MaxCpuPercent);
        Assert.Equal(55, saved.Hardware.CpuMaxThreadLoad!.Max);

        var md = SessionMarkdown.Render(saved);
        Assert.Contains("## Hitches and likely causes", md);
        Assert.Contains("`vram-full` ×3", md);
        Assert.Contains("## Background programs during the game", md);
        Assert.Contains("| MsMpEng.exe |", md);
    }

    [Fact]
    public void Paging_and_clock_drop_are_told_apart_from_unknown()
    {
        var (rec, procs) = Recorder();
        GameSession? saved = null;
        rec.SessionSaved += (s, _) => saved = s;
        for (var i = 0; i < 120; i++)
        {
            Tick(rec, procs,
                frameMax: i is 60 or 90 ? 200 : 20,
                faults: i is >= 58 and <= 60 ? 4000 : 20,
                cpuClock: i is >= 88 and <= 90 ? 2500 : 4600);
        }
        Gap(rec);

        var events = saved!.Hitches!.Events;
        Assert.Equal(2, events.Count);
        Assert.Equal(HitchCodes.Paging, events[0].Causes[0].Code);
        Assert.Contains("4000/s", events[0].Causes[0].Evidence);
        Assert.Equal(HitchCodes.ClockDrop, events[1].Causes[0].Code); // 80 °C is below the hot limit: not thermal
    }

    [Fact]
    public void A_driver_holding_a_cpu_is_a_driver_latency_hitch()
    {
        var (rec, procs) = Recorder();
        GameSession? saved = null;
        rec.SessionSaved += (s, _) => saved = s;
        for (var i = 0; i < 90; i++) Tick(rec, procs, frameMax: i == 60 ? 150 : 20, driverTime: i is >= 59 and <= 60 ? 42 : 1.5);
        Gap(rec);
        var e = Assert.Single(saved!.Hitches!.Events);
        Assert.Equal(HitchCodes.DriverLatency, e.Causes[0].Code);
        Assert.Contains("42%", e.Causes[0].Evidence);
        Assert.Equal(42, saved.Hardware.DriverTimeMaxCorePercent!.Max);
    }

    [Fact]
    public void Driver_time_is_the_busiest_core_of_dpc_plus_isr()
    {
        var (max, total) = ProcessActivitySnapshot.DriverTime([("0", 2), ("1", 20), ("_Total", 3)], [("0", 1), ("1", 5), ("_Total", 1)]);
        Assert.Equal(25, max);
        Assert.Equal(4, total);
        Assert.Equal((null, null), ProcessActivitySnapshot.DriverTime(null, null));
    }

    [Fact]
    public void Hitch_without_any_signal_is_unknown()
    {
        var (rec, procs) = Recorder();
        GameSession? saved = null;
        rec.SessionSaved += (s, _) => saved = s;
        for (var i = 0; i < 90; i++) Tick(rec, procs, frameMax: i == 60 ? 150 : 20);
        Gap(rec);
        var e = Assert.Single(saved!.Hitches!.Events);
        Assert.Equal(HitchCodes.Unknown, Assert.Single(e.Causes).Code);
    }

    [Fact]
    public void Steady_memory_growth_is_a_leak_finding()
    {
        var (rec, procs) = Recorder();
        GameSession? saved = null;
        rec.SessionSaved += (s, _) => saved = s;
        for (var i = 0; i < 25 * 60; i++) Tick(rec, procs, frameMax: 20, gamePrivMb: 4000 + i * 3000.0 / (25 * 60));
        Gap(rec);

        var g = saved!.GameProcess!;
        Assert.Equal(4000, g.PrivateMbStart);
        Assert.InRange(g.PrivateGrowthMbPerHour!.Value, 7000, 7400);
        Assert.True(g.PrivateGrowthR2 > 0.99);
        Assert.Contains(saved.Findings, f => f.Code == "memory-growth");
    }

    [Fact]
    public void Flat_memory_is_not_a_leak()
    {
        var (rec, procs) = Recorder();
        GameSession? saved = null;
        rec.SessionSaved += (s, _) => saved = s;
        var rnd = new Random(3);
        for (var i = 0; i < 25 * 60; i++) Tick(rec, procs, frameMax: 20, gamePrivMb: 6000 + rnd.Next(-300, 300));
        Gap(rec);
        Assert.DoesNotContain(saved!.Findings, f => f.Code == "memory-growth");
        Assert.Equal(0, saved.Hitches!.Episodes);
    }

    [Fact]
    public void Old_reports_without_new_sections_still_render()
    {
        var md = SessionMarkdown.Render(new GameSession { Game = Game, Id = "x" });
        Assert.DoesNotContain("## Hitches", md);
        Assert.DoesNotContain("## Background programs", md);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
