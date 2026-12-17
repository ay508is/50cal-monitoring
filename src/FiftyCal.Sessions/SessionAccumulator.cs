using FiftyCal.Core.Live;

namespace FiftyCal.Sessions;

/// <summary>FPS readings of the game for one tick (from the /fps/{exe}/... readings the FPS tracker adds to each sample).</summary>
public readonly record struct GameTick(string Game, double? Fps, double? Low1Fps, double? Stutters);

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

    public SessionAccumulator(string game, DateTimeOffset start, SessionOptions options)
    {
        Game = game;
        Start = start;
        End = start;
        _o = options;
    }

    public string Game { get; }

    /// <summary>Filled in the background soon after the start (reading configs and the driver takes a moment).</summary>
    public volatile FiftyCal.Core.Games.GameGraphics? Graphics;
    public DateTimeOffset Start { get; }
    public DateTimeOffset End { get; private set; }
    public string Id => Start.UtcDateTime.ToString("yyyyMMdd-HHmmss") + "-" + SessionStore.SafeName(Game);
    public FrameHistogram Frames { get; } = new();
    public string? CpuName { get; private set; }
    public string? GpuName { get; private set; }
    public int Ticks => _ticks;

    public void AddTick(DateTimeOffset t, GameTick g, LiveSnapshot hw)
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
