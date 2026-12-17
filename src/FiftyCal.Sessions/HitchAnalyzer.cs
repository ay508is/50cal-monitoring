using System.Globalization;
using FiftyCal.Core.Processes;

namespace FiftyCal.Sessions;

/// <summary>What the PC was doing in one second of the game (hardware sensors + per-program activity).</summary>
public sealed record SecondSample
{
    public DateTimeOffset T { get; init; }
    /// <summary>Longest frame of the second, ms (PresentMon). Null without a frame feed.</summary>
    public double? FrameMaxMs { get; init; }
    public double? AvgFrameMs { get; init; }
    /// <summary>The game was alive but presented no frames.</summary>
    public bool Frozen { get; init; }
    public double? CpuLoad { get; init; }
    /// <summary>Busiest CPU core/thread, %: a game limited by one thread shows ~100% here and 20–40% in total load.</summary>
    public double? MaxThreadLoad { get; init; }
    public double? GpuLoad { get; init; }
    public double? VramPercent { get; init; }
    public double? RamPercent { get; init; }
    /// <summary>System-wide hard page faults per second (reads from the page file / mapped files).</summary>
    public double? HardFaultsPerSec { get; init; }
    /// <summary>Busiest CPU's time in driver DPCs + interrupts, %.</summary>
    public double? DriverTimePercent { get; init; }
    public double? GameCpuPercent { get; init; }
    public double? GameReadMBps { get; init; }
    public double? CpuTemp { get; init; }
    public double? GpuTemp { get; init; }
    public double? CpuClockMhz { get; init; }
    public double? GpuClockMhz { get; init; }
    public bool? OnBattery { get; init; }
    /// <summary>Busiest other programs this second (CPU, I/O, GPU), not the game.</summary>
    public IReadOnlyList<ProcessUsage> Others { get; init; } = [];

    internal bool Hitch { get; set; }
}

/// <summary>
/// Finds hitches (a frame much longer than usual, or seconds with no frames) and explains each one from what the PC was
/// doing in the seconds around it, compared with the minute before. Every cause carries its evidence (numbers) and a
/// heuristic confidence 0..1; thresholds and confidences are GUESSES to be tuned on real sessions.
/// Frames reach us about a second late (ETW batches), so the window is 3 s before to 1 s after the hitch second.
/// </summary>
public sealed class HitchAnalyzer
{
    public const int MaxStoredEvents = 40;
    private const int Before = 3, After = 1, BaselineSeconds = 60, KeepSeconds = 90;

    private readonly SessionOptions _o;
    private readonly DateTimeOffset _start;
    private readonly LinkedList<SecondSample> _ring = new();
    private readonly List<double> _recentFrameMs = [];
    private readonly List<HitchEvent> _events = [];
    private readonly Dictionary<string, int> _primary = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _any = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _processHits = new(StringComparer.OrdinalIgnoreCase);
    private Episode? _open;
    private readonly List<Episode> _pending = [];

    public HitchAnalyzer(DateTimeOffset start, SessionOptions options)
    {
        _start = start;
        _o = options;
    }

    public int Episodes { get; private set; }

    /// <summary>Background programs named as a cause, with the number of hitches each one coincided with.</summary>
    public IReadOnlyDictionary<string, int> ProcessHits => _processHits;

    /// <summary>Hitch threshold now: max(HitchMinMs, 4 × median frame time of the last minute).</summary>
    public double Threshold
    {
        get
        {
            var median = _recentFrameMs.Count >= 5 ? Median(_recentFrameMs) : null;
            return Math.Max(_o.HitchMinMs, (median ?? 0) * _o.HitchFactor);
        }
    }

    public void Add(SecondSample s)
    {
        s.Hitch = s.Frozen || s.FrameMaxMs is { } m && m >= Threshold;
        if (!s.Hitch && s.AvgFrameMs is { } avg and > 0)
        {
            _recentFrameMs.Add(avg);
            if (_recentFrameMs.Count > BaselineSeconds) _recentFrameMs.RemoveAt(0);
        }
        _ring.AddLast(s);
        while (_ring.Count > KeepSeconds) _ring.RemoveFirst();

        if (s.Hitch)
        {
            if (_open is { } e && (s.T - e.Last).TotalSeconds <= 2) e.Extend(s);
            else
            {
                if (_open is not null) _pending.Add(_open);
                _open = new Episode(s);
            }
        }
        else if (_open is { } e && (s.T - e.Last).TotalSeconds > 2)
        {
            _pending.Add(e);
            _open = null;
        }

        foreach (var p in _pending.Where(p => (s.T - p.Last).TotalSeconds >= After).ToList())
        {
            Analyze(p);
            _pending.Remove(p);
        }
    }

    /// <summary>Analyzes what is still open (end of session) and returns the report part.</summary>
    public HitchReport Build()
    {
        foreach (var p in _pending.ToList()) Analyze(p);
        _pending.Clear();
        if (_open is { } o) { Analyze(o); _open = null; }
        return Report();
    }

    /// <summary>Report without closing open episodes (checkpoints, in-progress view).</summary>
    public HitchReport Report() => new()
    {
        Episodes = Episodes,
        ThresholdMs = Math.Round(Threshold, 1),
        PrimaryCauses = _primary.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Select(kv => new HitchCauseCount(kv.Key, kv.Value)).ToList(),
        AnyCauses = _any.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Select(kv => new HitchCauseCount(kv.Key, kv.Value)).ToList(),
        Events = _events.OrderByDescending(e => e.Severity).Take(MaxStoredEvents).OrderBy(e => e.T).ToList(),
    };

    private void Analyze(Episode e)
    {
        Episodes++;
        var from = e.First.AddSeconds(-Before);
        var to = e.Last.AddSeconds(After);
        var window = _ring.Where(x => x.T >= from && x.T <= to).ToList();
        var baseline = _ring.Where(x => x.T < from && x.T >= from.AddSeconds(-BaselineSeconds) && !x.Hitch).ToList();
        var causes = Causes(window, baseline);

        var primary = causes.Count > 0 ? causes[0].Code : HitchCodes.Unknown;
        _primary[primary] = _primary.GetValueOrDefault(primary) + 1;
        foreach (var c in causes) _any[c.Code] = _any.GetValueOrDefault(c.Code) + 1;
        foreach (var c in causes.Where(c => c.Code == HitchCodes.BackgroundProcess && c.Process is not null))
            _processHits[c.Process!] = _processHits.GetValueOrDefault(c.Process!) + 1;

        var ev = new HitchEvent
        {
            T = Math.Round((e.First - _start).TotalSeconds),
            Time = e.First,
            Seconds = e.Seconds,
            WorstFrameMs = e.WorstMs is { } w ? Math.Round(w, 1) : null,
            FrozenSeconds = e.Frozen,
            Causes = causes.Count > 0 ? causes : [new HitchCause
            {
                Code = HitchCodes.Unknown, Confidence = 0,
                Evidence = "No measured cause: memory, disk, CPU/GPU load, clocks and other programs looked as usual. Not measured yet: driver DPC/ISR latency, network, the game's own work.",
            }],
            Baseline = baseline.Count,
        };
        _events.Add(ev);
        // Keep memory bounded on very long sessions: drop the mildest stored events.
        if (_events.Count > MaxStoredEvents * 3)
        {
            var keep = _events.OrderByDescending(x => x.Severity).Take(MaxStoredEvents * 2).ToHashSet();
            _events.RemoveAll(x => !keep.Contains(x));
        }
    }

    internal List<HitchCause> Causes(List<SecondSample> w, List<SecondSample> b)
    {
        var list = new List<HitchCause>();
        if (w.Count == 0) return list;
        void Add(string code, double conf, string evidence, string? process = null) =>
            list.Add(new HitchCause { Code = code, Confidence = Math.Round(Math.Clamp(conf, 0, 1), 2), Evidence = evidence, Process = process });

        var fewBaseline = b.Count < 10;

        // Video memory full: textures/buffers are evicted to system RAM and fetched back over PCIe.
        if (Max(w, x => x.VramPercent) is { } vram && vram >= 95)
            Add(HitchCodes.VramFull, vram >= 98 ? 0.75 : 0.6, $"VRAM {N(vram)}% used.");

        // Paging: the game waited for data read back from the page file (or a memory-mapped file).
        var faults = Max(w, x => x.HardFaultsPerSec);
        var faultsBase = Median(b, x => x.HardFaultsPerSec) ?? 0;
        var ram = Max(w, x => x.RamPercent);
        var paging = faults is { } hf && hf >= Math.Max(_o.HardFaultsMin, faultsBase * 5 + 100);
        if (paging)
            Add(HitchCodes.Paging, ram is >= 85 ? 0.75 : 0.55,
                $"Hard page faults {N(faults)}/s vs {N(faultsBase)}/s usual" + (ram is { } r ? $"; RAM {N(r)}% used." : "."));
        else if (ram is >= 92)
            Add(HitchCodes.RamFull, 0.4, $"RAM {N(ram)}% used (no burst of page faults measured).");

        // Asset streaming: the game read a lot from disk right then.
        var read = Max(w, x => x.GameReadMBps);
        var readBase = Median(b, x => x.GameReadMBps) ?? 0;
        var streaming = read is { } rd && rd >= Math.Max(_o.StreamingMinMBps, readBase * 4 + 10);
        if (streaming)
            Add(HitchCodes.AssetStreaming, 0.5, $"The game read {N(read, 1)} MB/s vs {N(readBase, 1)} MB/s usual (loading assets from disk).");

        // One-off CPU work inside the game (shader compilation, loading logic): game CPU jumps, GPU waits.
        var gameCpu = Max(w, x => x.GameCpuPercent);
        var gameCpuBase = Median(b, x => x.GameCpuPercent);
        var gpuMin = Min(w, x => x.GpuLoad);
        var gpuBase = Median(b, x => x.GpuLoad);
        var core = LogicalCpusHint > 0 ? 100.0 / LogicalCpusHint : 6.25;
        if (gameCpu is { } gc && gameCpuBase is { } gcb && gc >= gcb * 1.5 && gc - gcb >= core * 1.5 && !streaming)
            Add(HitchCodes.GameCpuSpike, 0.35,
                $"The game's CPU use jumped to {N(gc)}% of the CPU vs {N(gcb)}% usual" + (gpuMin is { } g0 && gpuBase is { } gb0 ? $", GPU load fell to {N(g0)}% (usual {N(gb0)}%)" : "") +
                ": one-off work in the game, often shader compilation or loading logic.");

        // Main-thread limit: one thread pinned while the GPU starves.
        if (Max(w, x => x.MaxThreadLoad) is { } th && th >= 95 && gpuMin is { } gm && gpuBase is { } gbs && gbs - gm >= 20)
            Add(HitchCodes.CpuThreadLimit, 0.45, $"Busiest CPU thread at {N(th)}% while GPU load fell to {N(gm)}% (usual {N(gbs)}%): the game's main thread could not keep up.");

        // Driver latency: a driver held one CPU in DPC/ISR (network, audio, storage, ACPI/battery drivers): threads on it wait.
        if (Max(w, x => x.DriverTimePercent) is { } dt && dt >= _o.DriverTimeMin && dt >= (Median(b, x => x.DriverTimePercent) ?? 0) * 3)
            Add(HitchCodes.DriverLatency, dt >= 30 ? 0.6 : 0.45,
                $"One CPU spent {N(dt)}% of its time in driver DPCs/interrupts vs {N(Median(b, x => x.DriverTimePercent))}% usual: a driver blocked it (check with the driver latency test).");

        // Other programs that woke up right then.
        var others = w.SelectMany(x => x.Others).GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var best = new List<(string Name, double Score, string Evidence)>();
        foreach (var g in others)
        {
            var name = g.Key;
            if (IsIgnoredProcess(name)) continue;
            double cpu = g.Max(p => p.CpuPercent), io = g.Max(p => p.IoMBps), gpu = g.Max(p => p.GpuPercent ?? 0);
            double cpuB = Median(b, x => x.Others.FirstOrDefault(p => Same(p.Name, name))?.CpuPercent ?? 0) ?? 0;
            double ioB = Median(b, x => x.Others.FirstOrDefault(p => Same(p.Name, name))?.IoMBps ?? 0) ?? 0;
            double gpuB = Median(b, x => x.Others.FirstOrDefault(p => Same(p.Name, name))?.GpuPercent ?? 0) ?? 0;
            var parts = new List<string>();
            double score = 0;
            if (cpu >= Math.Max(_o.BackgroundCpuMin, cpuB + 8)) { parts.Add($"CPU {N(cpu)}% (usual {N(cpuB)}%)"); score += cpu / 10; }
            if (io >= Math.Max(_o.BackgroundIoMinMBps, ioB * 4)) { parts.Add($"I/O {N(io, 1)} MB/s (usual {N(ioB, 1)})"); score += io / 30; }
            if (gpu >= Math.Max(15, gpuB + 10)) { parts.Add($"GPU {N(gpu)}% (usual {N(gpuB)}%)"); score += gpu / 10; }
            if (parts.Count > 0) best.Add((name, score, string.Join(", ", parts)));
        }
        foreach (var (name, score, ev) in best.OrderByDescending(x => x.Score).Take(2))
            Add(HitchCodes.BackgroundProcess, list.Count == 0 ? 0.55 : 0.45, $"{name} became active: {ev}.", name);

        // Clocks dropped: heat or power limits (battery, power plan, laptop power mode).
        AddClockDrop(list, w, b, cpu: true);
        AddClockDrop(list, w, b, cpu: false);

        // Power source changed to battery.
        if (w.Any(x => x.OnBattery == true) && b.Count > 0 && b.All(x => x.OnBattery == false))
            Add(HitchCodes.PowerSource, 0.5, "The laptop switched to battery right then: CPU/GPU power limits drop.");

        if (fewBaseline)
            for (var i = 0; i < list.Count; i++)
                list[i] = list[i] with { Confidence = Math.Round(list[i].Confidence * 0.8, 2), Evidence = list[i].Evidence + " (little data before the hitch: less certain)" };

        return list.OrderByDescending(c => c.Confidence).ToList();
    }

    /// <summary>Set by the accumulator: logical CPUs, to tell "one more core busy" from noise.</summary>
    public int LogicalCpusHint { get; set; }

    private void AddClockDrop(List<HitchCause> list, List<SecondSample> w, List<SecondSample> b, bool cpu)
    {
        Func<SecondSample, double?> clock = cpu ? x => x.CpuClockMhz : x => x.GpuClockMhz;
        Func<SecondSample, double?> temp = cpu ? x => x.CpuTemp : x => x.GpuTemp;
        var low = Min(w, clock);
        var usual = Median(b, clock);
        if (low is not { } l || usual is not { } u || u <= 0 || l > u * 0.85) return;
        var hot = Max(w, temp) is { } t && t >= (cpu ? _o.CpuHotC : _o.GpuHotC);
        var who = cpu ? "CPU" : "GPU";
        var drop = Math.Round((u - l) / u * 100);
        list.Add(hot
            ? new HitchCause { Code = cpu ? HitchCodes.CpuThrottling : HitchCodes.GpuThrottling, Confidence = 0.55,
                Evidence = $"{who} clock fell to {N(l)} MHz from {N(u)} MHz usual (-{drop}%) at {N(Max(w, temp))} °C: thermal throttling." }
            : new HitchCause { Code = HitchCodes.ClockDrop, Confidence = 0.3,
                Evidence = $"{who} clock fell to {N(l)} MHz from {N(u)} MHz usual (-{drop}%) without overheating: power limit, power plan or laptop power mode." });
    }

    /// <summary>Not "background programs": Windows' own accounting entries and the monitor itself.</summary>
    internal static bool IsIgnoredProcess(string name) =>
        name is "Idle" or "System" or "Registry" or "Secure System" or "Memory Compression" or "Interrupts"
        || name.StartsWith("FiftyCal.", StringComparison.OrdinalIgnoreCase)
        || name.Equals("PresentMon.exe", StringComparison.OrdinalIgnoreCase);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static double? Max(List<SecondSample> l, Func<SecondSample, double?> f)
    {
        double? m = null;
        foreach (var x in l) if (f(x) is { } v && double.IsFinite(v) && (m is null || v > m)) m = v;
        return m;
    }

    private static double? Min(List<SecondSample> l, Func<SecondSample, double?> f)
    {
        double? m = null;
        foreach (var x in l) if (f(x) is { } v && double.IsFinite(v) && (m is null || v < m)) m = v;
        return m;
    }

    private static double? Median(List<SecondSample> l, Func<SecondSample, double?> f) =>
        Median(l.Select(f).Where(v => v is { } x && double.IsFinite(x)).Select(v => v!.Value).ToList());

    private static double? Median(List<double> v)
    {
        if (v.Count == 0) return null;
        var s = v.OrderBy(x => x).ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    private static string N(double? v, int digits = 0) =>
        v is { } x ? Math.Round(x, digits).ToString(digits == 0 ? "0" : "0." + new string('#', digits), CultureInfo.InvariantCulture) : "?";

    private sealed class Episode
    {
        public Episode(SecondSample s)
        {
            First = Last = s.T;
            Add(s);
        }
        public DateTimeOffset First { get; }
        public DateTimeOffset Last { get; private set; }
        public int Seconds { get; private set; }
        public int Frozen { get; private set; }
        public double? WorstMs { get; private set; }

        public void Extend(SecondSample s)
        {
            Last = s.T;
            Add(s);
        }

        private void Add(SecondSample s)
        {
            Seconds++;
            if (s.Frozen) Frozen++;
            if (s.FrameMaxMs is { } m && (WorstMs is null || m > WorstMs)) WorstMs = m;
        }
    }
}

public static class HitchCodes
{
    public const string VramFull = "vram-full";
    public const string Paging = "paging";
    public const string RamFull = "ram-full";
    public const string AssetStreaming = "asset-streaming";
    public const string GameCpuSpike = "game-cpu-spike";
    public const string CpuThreadLimit = "cpu-thread-limit";
    public const string BackgroundProcess = "background-process";
    public const string CpuThrottling = "cpu-throttling";
    public const string GpuThrottling = "gpu-throttling";
    public const string ClockDrop = "clock-drop";
    public const string PowerSource = "power-source";
    public const string DriverLatency = "driver-latency";
    public const string Unknown = "unknown";
}

/// <summary>Hitches of a session and their likely causes.</summary>
public sealed record HitchReport
{
    /// <summary>Hitch episodes found (consecutive hitch seconds count as one).</summary>
    public int Episodes { get; init; }
    /// <summary>Frame time a hitch needed at the end of the session, ms.</summary>
    public double ThresholdMs { get; init; }
    /// <summary>How often each cause was the most likely one.</summary>
    public List<HitchCauseCount> PrimaryCauses { get; init; } = [];
    /// <summary>How often each cause was present at all (a hitch can have several).</summary>
    public List<HitchCauseCount> AnyCauses { get; init; } = [];
    /// <summary>The worst episodes (up to 40), in time order.</summary>
    public List<HitchEvent> Events { get; init; } = [];
}

public sealed record HitchCauseCount(string Code, int Count);

public sealed record HitchEvent
{
    /// <summary>Seconds from the session start.</summary>
    public double T { get; init; }
    public DateTimeOffset Time { get; init; }
    public int Seconds { get; init; }
    public double? WorstFrameMs { get; init; }
    public int FrozenSeconds { get; init; }
    /// <summary>Most likely first.</summary>
    public List<HitchCause> Causes { get; init; } = [];
    /// <summary>Normal seconds before the hitch used as "usual" values.</summary>
    public int Baseline { get; init; }

    internal double Severity => FrozenSeconds * 1000.0 + (WorstFrameMs ?? 0);
}

public sealed record HitchCause
{
    /// <summary>See <see cref="HitchCodes"/>.</summary>
    public string Code { get; init; } = "";
    /// <summary>Heuristic 0..1, not a probability.</summary>
    public double Confidence { get; init; }
    /// <summary>English, with the numbers.</summary>
    public string Evidence { get; init; } = "";
    /// <summary>Program name for background-process.</summary>
    public string? Process { get; init; }
}
