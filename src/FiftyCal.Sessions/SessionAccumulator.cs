using FiftyCal.Core.Live;
using FiftyCal.Core.Models;
using FiftyCal.Core.Processes;

namespace FiftyCal.Sessions;

/// <summary>FPS readings of the game for one tick (from the /fps/{exe}/... readings the FPS tracker adds to each sample).</summary>
public readonly record struct GameTick(string Game, double? Fps, double? Low1Fps, double? Stutters, double? FrameTimeMaxMs = null, double? AvgFrameTimeMs = null);

/// <summary>Extra per-second data besides the dashboard snapshot: busiest CPU thread and per-program activity.</summary>
public sealed record TickContext(double? MaxThreadLoad, ProcessActivitySnapshot? Processes)
{
    /// <summary>Pings and traffic per program this second (agent's network monitor), if any.</summary>
    public FiftyCal.Core.Network.NetworkTick? Network { get; init; }

    /// <summary>Busiest CPU core/thread load from the LHM readings ("CPU Core #3", "CPU Core #3 Thread #1", "CPU Core Max").</summary>
    public static double? MaxThread(IReadOnlyList<SensorReading> readings)
    {
        double? max = null;
        foreach (var r in readings)
        {
            if (r.HardwareType != "Cpu" || r.SensorType != "Load" || r.Value is not { } v || !float.IsFinite(v)) continue;
            if (!r.SensorName.Contains("Core", StringComparison.Ordinal) || r.SensorName.Contains("Total", StringComparison.Ordinal)) continue;
            if (max is null || v > max) max = v;
        }
        return max;
    }
}

/// <summary>Collects one game run: per-second ticks from the agent and every frame from the FPS tracker. Not thread-safe.</summary>
public sealed class SessionAccumulator
{
    private readonly SessionOptions _o;
    private readonly List<Bucket> _buckets = [];
    private readonly Dictionary<string, Agg> _hw = [];
    private readonly Agg _fps1s = new();
    private readonly Agg _low1 = new();
    private double _stutterTicks;
    private int _ticks, _batteryTicks, _batteryKnown, _freeze, _freezeRun, _longestFreeze;
    private int _cpuHot, _gpuHot;
    private readonly Agg _cpuClockHot = new(), _cpuClockCool = new(), _cpuClockWarm = new(), _gpuClockHot = new(), _gpuClockCool = new(), _gpuClockWarm = new();
    private double? _vramTotal, _ramTotal;
    private readonly HitchAnalyzer _hitches;
    private readonly Dictionary<string, ProcAgg> _procs = new(StringComparer.OrdinalIgnoreCase);
    private int _procTicks;
    private readonly List<(double T, double Mb)> _privateTrend = [];
    private double? _privateFirst, _privateLast;

    public SessionAccumulator(string game, DateTimeOffset start, SessionOptions options)
    {
        Game = game;
        Start = start;
        End = start;
        _o = options;
        _hitches = new HitchAnalyzer(start, options) { LogicalCpusHint = Environment.ProcessorCount };
    }

    public string Game { get; }

    /// <summary>Filled in the background soon after the start (reading configs and the driver takes a moment).</summary>
    public volatile FiftyCal.Core.Games.GameGraphics? Graphics;
    public volatile FiftyCal.Core.Inventory.SystemInventory? Inventory;
    public volatile FiftyCal.Core.Inventory.GameVersion? Version;
    public DateTimeOffset Start { get; }
    public DateTimeOffset End { get; private set; }
    public string Id => Start.UtcDateTime.ToString("yyyyMMdd-HHmmss") + "-" + SessionStore.SafeName(Game);
    public FrameHistogram Frames { get; } = new();
    public FramePacingAccumulator Pacing { get; } = new();
    private NetworkAccumulator? _net;
    public string? CpuName { get; private set; }
    public string? GpuName { get; private set; }
    public int Ticks => _ticks;

    public void AddTick(DateTimeOffset t, GameTick g, LiveSnapshot hw, TickContext? ctx = null)
    {
        if (t < Start) return;
        _ticks++;
        End = t;
        CpuName ??= hw.CpuName;
        GpuName ??= hw.GpuName;
        var b = BucketAt(t);

        var frozen = g.Fps is <= 0;
        if (frozen)
        {
            _freeze++;
            _freezeRun++;
            _longestFreeze = Math.Max(_longestFreeze, _freezeRun);
            b.Freeze++;
        }
        else
        {
            _freezeRun = 0;
            if (g.Fps is { } f)
            {
                _fps1s.Add(f);
                b.Fps.Add(f);
            }
            if (g.Low1Fps is { } l && l > 0)
            {
                _low1.Add(l);
                b.Low1.Add(l);
            }
            if (g.Stutters is { } s)
            {
                _stutterTicks += s;
                b.Stutters += (int)s;
            }
        }

        Add("cpuTemp", hw.CpuTemp); Add("cpuLoad", hw.CpuLoad); Add("cpuClock", hw.CpuClockMhz); Add("cpuPower", hw.CpuPowerW);
        Add("gpuTemp", hw.GpuTemp); Add("gpuHot", hw.GpuHotSpot); Add("gpuLoad", hw.GpuLoad); Add("gpuClock", hw.GpuClockMhz);
        Add("gpuPower", hw.GpuPowerW); Add("vram", hw.VramUsedMb); Add("ram", hw.RamUsedGb);
        _vramTotal = hw.VramTotalMb ?? _vramTotal;
        _ramTotal = hw.RamTotalGb ?? _ramTotal;

        if (hw.CpuTemp is { } ct) b.CpuTemp.Add(ct);
        if (hw.GpuTemp is { } gt) b.GpuTemp.Add(gt);
        if (hw.CpuLoad is { } cl) b.CpuLoad.Add(cl);
        if (hw.GpuLoad is { } gl) b.GpuLoad.Add(gl);
        if (hw.CpuClockMhz is { } cc) b.CpuClock.Add(cc);
        if (hw.GpuClockMhz is { } gc) b.GpuClock.Add(gc);

        // Throttling evidence: the clock while hot vs while clearly below the limit. Only while the game renders.
        if (!frozen)
        {
            // Hot seconds count even when the clock is unknown (some CPUs report no usable clock); clocks only feed the comparison.
            if (hw.CpuTemp is { } c)
            {
                if (c >= _o.CpuHotC) { _cpuHot++; if (hw.CpuClockMhz is { } cf) _cpuClockHot.Add(cf); }
                else if (hw.CpuClockMhz is { } cf)
                {
                    _cpuClockWarm.Add(cf);
                    if (c < _o.CpuHotC - 10) _cpuClockCool.Add(cf);
                }
            }
            if (hw.GpuTemp is { } gpt)
            {
                if (gpt >= _o.GpuHotC) { _gpuHot++; if (hw.GpuClockMhz is { } gf) _gpuClockHot.Add(gf); }
                else if (hw.GpuClockMhz is { } gf)
                {
                    _gpuClockWarm.Add(gf);
                    if (gpt < _o.GpuHotC - 10) _gpuClockCool.Add(gf);
                }
            }
        }

        if (hw.BatteryPercent is not null)
        {
            _batteryKnown++;
            if (hw.BatteryDischargeW is not null) _batteryTicks++;
        }

        AddProcesses(t, g, hw, ctx, frozen);
    }

    private void AddProcesses(DateTimeOffset t, GameTick g, LiveSnapshot hw, TickContext? ctx, bool frozen)
    {
        if (ctx?.MaxThreadLoad is { } th) Add("thread", (float)th);
        if (ctx?.Network is { } net) (_net ??= new NetworkAccumulator(Game)).Add(net);
        var snap = ctx?.Processes;
        var game = snap?.Find(Game);
        if (snap is not null)
        {
            _procTicks++;
            Add("faults", (float)snap.HardFaultsPerSec);
            if (snap.DriverTimeMaxCorePercent is { } dt) Add("dpc", (float)dt);
            foreach (var p in snap.Processes)
            {
                if (ReferenceEquals(p, game) || HitchAnalyzer.IsIgnoredProcess(p.Name)) continue;
                if (p.CpuPercent < 0.05 && p.IoMBps < 0.01 && p.GpuPercent is null or < 0.1 && !_procs.ContainsKey(p.Name)) continue;
                if (!_procs.TryGetValue(p.Name, out var a)) _procs[p.Name] = a = new ProcAgg();
                a.Add(p);
            }
        }
        if (game is not null)
        {
            Add("gameCpu", (float)game.CpuPercent);
            if (game.GpuPercent is { } gg) Add("gameGpu", (float)gg);
            Add("gamePrivate", (float)game.PrivateMb);
            Add("gameRead", (float)game.ReadMBps);
            Add("gameFaults", (float)game.HardFaultsPerSec);
            _privateFirst ??= game.PrivateMb;
            _privateLast = game.PrivateMb;
            var sec = (t - Start).TotalSeconds;
            if (_privateTrend.Count == 0 || sec - _privateTrend[^1].T >= 10) _privateTrend.Add((sec, game.PrivateMb));
        }

        var others = snap is null ? [] : snap.Processes
            .Where(p => !ReferenceEquals(p, game) && !HitchAnalyzer.IsIgnoredProcess(p.Name))
            .OrderByDescending(p => p.CpuPercent).Take(5)
            .Concat(snap.Processes.Where(p => !ReferenceEquals(p, game) && !HitchAnalyzer.IsIgnoredProcess(p.Name)).OrderByDescending(p => p.IoMBps).Take(3))
            .Concat(snap.Processes.Where(p => !ReferenceEquals(p, game) && !HitchAnalyzer.IsIgnoredProcess(p.Name) && p.GpuPercent is > 0).OrderByDescending(p => p.GpuPercent).Take(3))
            .Distinct().ToList();

        _hitches.Add(new SecondSample
        {
            T = t,
            FrameMaxMs = frozen ? null : g.FrameTimeMaxMs,
            AvgFrameMs = frozen ? null : g.AvgFrameTimeMs,
            Frozen = frozen,
            CpuLoad = hw.CpuLoad,
            MaxThreadLoad = ctx?.MaxThreadLoad,
            GpuLoad = hw.GpuLoad,
            VramPercent = hw.VramUsedMb is { } vu && hw.VramTotalMb is > 0 ? vu / hw.VramTotalMb.Value * 100 : null,
            RamPercent = hw.RamUsedGb is { } ru && hw.RamTotalGb is > 0 ? ru / hw.RamTotalGb.Value * 100 : null,
            HardFaultsPerSec = snap?.HardFaultsPerSec,
            DriverTimePercent = snap?.DriverTimeMaxCorePercent,
            GameCpuPercent = game?.CpuPercent,
            GameReadMBps = game?.ReadMBps,
            CpuTemp = hw.CpuTemp,
            GpuTemp = hw.GpuTemp,
            CpuClockMhz = hw.CpuClockMhz,
            GpuClockMhz = hw.GpuClockMhz,
            OnBattery = hw.BatteryPercent is null ? null : hw.BatteryDischargeW is not null,
            Others = others,
        });
    }

    private void Add(string key, float? v)
    {
        if (v is not { } x || !float.IsFinite(x)) return;
        if (!_hw.TryGetValue(key, out var a)) _hw[key] = a = new Agg();
        a.Add(x);
    }

    private Bucket BucketAt(DateTimeOffset t)
    {
        var step = Math.Max(1, _o.TimelineStep.TotalSeconds);
        var i = (int)((t - Start).TotalSeconds / step);
        while (_buckets.Count <= i) _buckets.Add(new Bucket(_buckets.Count * step));
        return _buckets[i];
    }

    /// <summary>Builds the report (without comparison/findings, see <see cref="SessionAnalyzer"/>).</summary>
    public GameSession Build(string endReason)
    {
        var duration = Math.Max(0, (End - Start).TotalSeconds);
        var minutes = Math.Max(duration / 60, 1 / 60.0);
        FrameSummary frames;
        if (Frames.Count >= 100)
        {
            var median = Frames.Percentile(0.5)!.Value;
            var threshold = Math.Max(median * _o.StutterFactor, median + _o.StutterMinExtraMs);
            var p99 = Frames.Percentile(0.99);
            var p999 = Frames.Count >= 1000 ? Frames.Percentile(0.999) : null;
            var stutters = Frames.CountAbove(threshold);
            frames = new FrameSummary
            {
                Frames = Frames.Count,
                AvgFps = R1(Frames.AvgFps),
                Low1Fps = p99 is > 0 ? R1(1000 / p99) : null,
                Low01Fps = p999 is > 0 ? R1(1000 / p999) : null,
                MedianFrameTimeMs = R2(median),
                P99FrameTimeMs = R2(p99),
                MaxFrameTimeMs = R1(Frames.MaxMs),
                MinFps1s = R1(_fps1s.MinOrNull),
                MaxFps1s = R1(_fps1s.MaxOrNull),
                Stutters = stutters,
                StuttersPerMinute = R1(stutters / minutes),
                Hitches100Ms = Frames.CountAbove(100),
                FreezeSeconds = _freeze,
                LongestFreezeSeconds = _longestFreeze,
                Source = "frames",
            };
        }
        else
        {
            // No frame feed (FPS tracker without observers, or a very short run): per-second values only.
            frames = new FrameSummary
            {
                Frames = Frames.Count,
                AvgFps = R1(_fps1s.AvgOrNull),
                Low1Fps = R1(_low1.AvgOrNull),
                MinFps1s = R1(_fps1s.MinOrNull),
                MaxFps1s = R1(_fps1s.MaxOrNull),
                Stutters = (long)_stutterTicks,
                StuttersPerMinute = R1(_stutterTicks / minutes),
                FreezeSeconds = _freeze,
                LongestFreezeSeconds = _longestFreeze,
                Source = "per-second",
            };
        }

        var hw = new HardwareSummary
        {
            CpuTemp = S("cpuTemp"), CpuLoad = S("cpuLoad"), CpuClockMhz = S("cpuClock", 0), CpuPowerW = S("cpuPower"),
            GpuTemp = S("gpuTemp"), GpuHotSpot = S("gpuHot"), GpuLoad = S("gpuLoad"), GpuClockMhz = S("gpuClock", 0), GpuPowerW = S("gpuPower"),
            VramUsedMb = S("vram", 0), VramTotalMb = R1(_vramTotal), RamUsedGb = S("ram"), RamTotalGb = R1(_ramTotal),
            CpuHotSeconds = _cpuHot,
            CpuClockWhenHotMhz = R0(_cpuClockHot.AvgOrNull),
            CpuClockWhenCoolMhz = R0(Reference(_cpuClockCool, _cpuClockWarm)),
            GpuHotSeconds = _gpuHot,
            GpuClockWhenHotMhz = R0(_gpuClockHot.AvgOrNull),
            GpuClockWhenCoolMhz = R0(Reference(_gpuClockCool, _gpuClockWarm)),
            CpuMaxThreadLoad = S("thread"),
            HardFaultsPerSec = S("faults", 0),
            DriverTimeMaxCorePercent = S("dpc"),
            OnBatteryShare = _batteryKnown > 0 ? Math.Round((double)_batteryTicks / _batteryKnown, 2) : null,
        };

        return new GameSession
        {
            Id = Id,
            Game = Game,
            Start = Start,
            End = End,
            DurationSeconds = Math.Round(duration),
            EndReason = endReason,
            Machine = Environment.MachineName,
            CpuName = CpuName,
            GpuName = GpuName,
            Frames = frames,
            Hardware = hw,
            Timeline = _buckets.Where(b => b.Any).Select(b => b.ToPoint()).ToList(),
            Graphics = Graphics,
            Inventory = Inventory,
            GameVersion = Version,
            Hitches = endReason == EndReasons.InProgress ? _hitches.Report() : _hitches.Build(),
            BackgroundProcesses = _procTicks == 0 ? null : BackgroundList(),
            GameProcess = GameProcessSummary(),
            Network = _net?.Build(),
            FramePacing = Pacing.Build(Inventory?.Displays.FirstOrDefault(d => d.Primary)?.RefreshHz ?? Inventory?.Displays.FirstOrDefault()?.RefreshHz),
        };
    }

    private List<BackgroundProcess> BackgroundList()
    {
        var hits = _hitches.ProcessHits;
        return _procs
            .Select(kv => kv.Value.ToRecord(kv.Key, _procTicks, hits.GetValueOrDefault(kv.Key)))
            .Where(p => p.AvgCpuPercent >= 0.5 || p.Hitches > 0 || p.MaxGpuPercent >= 10 || p.AvgIoMBps >= 1)
            .OrderByDescending(p => p.Hitches).ThenByDescending(p => p.AvgCpuPercent + (p.AvgGpuPercent ?? 0) + p.AvgIoMBps / 5)
            .Take(10)
            .ToList();
    }

    private GameProcessSummary? GameProcessSummary()
    {
        if (S("gamePrivate") is not { } priv) return null;
        var (slope, r2) = Trend(_privateTrend);
        return new GameProcessSummary
        {
            CpuPercent = S("gameCpu"),
            GpuPercent = S("gameGpu"),
            PrivateMb = S("gamePrivate", 0),
            PrivateMbStart = R0(_privateFirst),
            PrivateMbEnd = R0(_privateLast),
            PrivateGrowthMbPerHour = slope is { } sl ? Math.Round(sl * 3600) : null,
            PrivateGrowthR2 = r2 is { } r ? Math.Round(r, 2) : null,
            ReadMBps = S("gameRead"),
            HardFaultsPerSec = S("gameFaults"),
        };
    }

    /// <summary>Least-squares slope (per second) and R² of the points; null with fewer than 6 points or no spread.</summary>
    internal static (double? Slope, double? R2) Trend(IReadOnlyList<(double T, double Y)> pts)
    {
        if (pts.Count < 6) return (null, null);
        double n = pts.Count, mx = pts.Average(p => p.T), my = pts.Average(p => p.Y);
        double sxx = 0, sxy = 0, syy = 0;
        foreach (var (x, y) in pts)
        {
            sxx += (x - mx) * (x - mx);
            sxy += (x - mx) * (y - my);
            syy += (y - my) * (y - my);
        }
        if (sxx <= 0) return (null, null);
        var slope = sxy / sxx;
        var r2 = syy <= 0 ? 0 : sxy * sxy / (sxx * syy);
        return (slope, r2);
    }

    private sealed class ProcAgg
    {
        private int _n;
        private double _cpu, _cpuMax, _gpu, _gpuMax, _io, _ioMax, _privMax;
        private bool _gpuKnown;

        public void Add(ProcessUsage p)
        {
            _n++;
            _cpu += p.CpuPercent;
            _cpuMax = Math.Max(_cpuMax, p.CpuPercent);
            if (p.GpuPercent is { } g)
            {
                _gpuKnown = true;
                _gpu += g;
                _gpuMax = Math.Max(_gpuMax, g);
            }
            _io += p.IoMBps;
            _ioMax = Math.Max(_ioMax, p.IoMBps);
            _privMax = Math.Max(_privMax, p.PrivateMb);
        }

        /// <summary>Averages over all seconds with process data (a program absent in a second used nothing then).</summary>
        public BackgroundProcess ToRecord(string name, int ticks, int hitches) => new()
        {
            Name = name,
            AvgCpuPercent = Math.Round(_cpu / ticks, 1),
            MaxCpuPercent = Math.Round(_cpuMax, 1),
            AvgGpuPercent = _gpuKnown ? Math.Round(_gpu / ticks, 1) : null,
            MaxGpuPercent = _gpuKnown ? Math.Round(_gpuMax, 1) : null,
            AvgIoMBps = Math.Round(_io / ticks, 2),
            MaxIoMBps = Math.Round(_ioMax, 1),
            MaxPrivateMb = Math.Round(_privMax),
            Hitches = hitches,
        };
    }

    /// <summary>
    /// Clock to compare the hot seconds with: seconds well below the limit if there are enough of them,
    /// otherwise any seconds below the limit (a laptop that sits at 88–100 °C all game has no "cool" seconds).
    /// </summary>
    private static double? Reference(Agg cool, Agg belowLimit) => cool.N >= 30 ? cool.AvgOrNull : belowLimit.N >= 10 ? belowLimit.AvgOrNull : null;

    private Stat? S(string key, int digits = 1) =>
        _hw.TryGetValue(key, out var a) && a.N > 0
            ? new Stat(Math.Round(a.Min, digits), Math.Round(a.Sum / a.N, digits), Math.Round(a.Max, digits), a.N)
            : null;

    internal static double? R0(double? v) => v is { } x ? Math.Round(x) : null;
    internal static double? R1(double? v) => v is { } x ? Math.Round(x, 1) : null;
    internal static double? R2(double? v) => v is { } x ? Math.Round(x, 2) : null;

    private sealed class Agg
    {
        public int N;
        public double Sum, Min = double.MaxValue, Max = double.MinValue;
        public void Add(double v)
        {
            N++;
            Sum += v;
            if (v < Min) Min = v;
            if (v > Max) Max = v;
        }
        public double? AvgOrNull => N > 0 ? Sum / N : null;
        public double? MinOrNull => N > 0 ? Min : null;
        public double? MaxOrNull => N > 0 ? Max : null;
    }

    private sealed class Bucket(double t)
    {
        public readonly Agg Fps = new(), Low1 = new(), CpuTemp = new(), GpuTemp = new(), CpuLoad = new(), GpuLoad = new(), CpuClock = new(), GpuClock = new();
        public int Stutters, Freeze;
        public bool Any => Fps.N > 0 || Freeze > 0 || CpuTemp.N > 0 || GpuLoad.N > 0;

        public TimelinePoint ToPoint() => new()
        {
            T = t,
            Fps = R1(Fps.AvgOrNull),
            Low1Fps = R1(Low1.MinOrNull),
            CpuTempMax = R1(CpuTemp.MaxOrNull),
            GpuTempMax = R1(GpuTemp.MaxOrNull),
            CpuLoad = R0(CpuLoad.AvgOrNull),
            GpuLoad = R0(GpuLoad.AvgOrNull),
            CpuClockMhz = R0(CpuClock.AvgOrNull),
            GpuClockMhz = R0(GpuClock.AvgOrNull),
            Stutters = Stutters,
            FreezeSeconds = Freeze,
        };
    }
}
