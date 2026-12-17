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
