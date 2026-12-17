namespace FiftyCal.Core.Processes;

/// <summary>
/// What one program (all its processes with the same exe name) did during the last interval.
/// CPU and GPU are percent of the whole machine (a process that keeps one of 16 threads busy shows ~6%).
/// </summary>
public sealed record ProcessUsage(
    string Name,
    int Instances,
    double CpuPercent,
    double? GpuPercent,
    double ReadMBps,
    double WriteMBps,
    double HardFaultsPerSec,
    double PrivateMb,
    double WorkingSetMb)
{
    /// <summary>Disk + network + device I/O through the process, MB/s (Windows counts all three together).</summary>
    public double IoMBps => ReadMBps + WriteMBps;
}

/// <summary>All programs over one interval, busiest CPU first.</summary>
public sealed record ProcessActivitySnapshot(
    DateTimeOffset Time,
    double IntervalSeconds,
    int LogicalCpus,
    IReadOnlyList<ProcessUsage> Processes,
    double HardFaultsPerSec)
{
    /// <summary>
    /// Busiest logical CPU's share of time in DPCs + interrupts (drivers), %. High values starve the game's threads:
    /// stutter and audio crackle (LatencyMon territory). Null when the counters are unavailable.
    /// </summary>
    public double? DriverTimeMaxCorePercent { get; init; }
    /// <summary>The same over all CPUs, %.</summary>
    public double? DriverTimeTotalPercent { get; init; }

    /// <summary>Max over cores of DPC% + ISR% from "\Processor(*)\% DPC Time" / "% Interrupt Time" instances ("0", "1", ..., "_Total").</summary>
    public static (double? MaxCore, double? Total) DriverTime(IEnumerable<(string Instance, double Value)>? dpc, IEnumerable<(string Instance, double Value)>? isr)
    {
        if (dpc is null && isr is null) return (null, null);
        var sum = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (i, v) in (dpc ?? []).Concat(isr ?? []))
            if (double.IsFinite(v) && v >= 0) sum[i] = sum.GetValueOrDefault(i) + v;
        double? total = sum.TryGetValue("_Total", out var t) ? Math.Round(Math.Min(100, t), 2) : null;
        var cores = sum.Where(kv => !kv.Key.StartsWith('_')).Select(kv => kv.Value).ToList();
        return (cores.Count > 0 ? Math.Round(Math.Min(100, cores.Max()), 2) : null, total);
    }

    private Dictionary<string, ProcessUsage>? _byName;

    /// <summary>By exe name, case-insensitive ("Cyberpunk2077.exe").</summary>
    public ProcessUsage? Find(string name)
    {
        _byName ??= Processes.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return _byName.GetValueOrDefault(name);
    }
}

/// <summary>Latest per-program activity (CPU, GPU, I/O, memory, hard page faults). Null until two samples were taken.</summary>
public interface IProcessActivitySource
{
    ProcessActivitySnapshot? Latest { get; }
}
