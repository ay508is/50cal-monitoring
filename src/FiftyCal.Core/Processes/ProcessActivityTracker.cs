namespace FiftyCal.Core.Processes;

/// <summary>
/// Turns two consecutive process lists into per-program rates (CPU %, MB/s, hard faults/s).
/// Processes are matched by pid and start time, so a reused pid is a new process. Not thread-safe.
/// </summary>
public sealed class ProcessActivityTracker
{
    private Dictionary<(int Pid, long Create), RawProcess> _prev = [];
    private DateTimeOffset _prevTime;
    private readonly int _cpus;

    public ProcessActivityTracker(int logicalCpus) => _cpus = Math.Max(1, logicalCpus);

    /// <param name="gpuByPid">GPU use per pid, % of the busiest engine type (as Task Manager shows), or null if unknown.</param>
    /// <returns>Null on the first call (no interval yet) or if the clock went backwards.</returns>
    public ProcessActivitySnapshot? Update(DateTimeOffset now, IReadOnlyList<RawProcess> processes, IReadOnlyDictionary<int, double>? gpuByPid)
    {
        var current = new Dictionary<(int, long), RawProcess>(processes.Count);
        foreach (var p in processes) current[(p.Pid, p.CreateTime)] = p;
        var seconds = (now - _prevTime).TotalSeconds;
        var hadPrev = _prev.Count > 0;
        var prev = _prev;
        _prev = current;
        _prevTime = now;
        if (!hadPrev || seconds <= 0.05 || seconds > 30) return null;

        var groups = new Dictionary<string, Acc>(StringComparer.OrdinalIgnoreCase);
        double faults = 0;
        foreach (var p in processes)
        {
            if (p.Pid == 0) continue; // Idle: "free CPU", not a program
            if (!groups.TryGetValue(p.Name, out var a)) groups[p.Name] = a = new Acc();
            a.Instances++;
            a.Private += p.PrivateBytes;
            a.WorkingSet += p.WorkingSetBytes;
            if (gpuByPid is not null && gpuByPid.TryGetValue(p.Pid, out var g)) a.Gpu = (a.Gpu ?? 0) + g;
            else if (gpuByPid is not null) a.Gpu ??= 0;
            if (!prev.TryGetValue((p.Pid, p.CreateTime), out var o)) continue; // started during the interval: rates from the next one
            a.Cpu += Math.Max(0, p.CpuTime100ns - o.CpuTime100ns);
            a.Read += Math.Max(0, p.ReadBytes - o.ReadBytes);
            a.Write += Math.Max(0, p.WriteBytes - o.WriteBytes);
            var f = p.HardFaults >= o.HardFaults ? p.HardFaults - o.HardFaults : 0;
            a.Faults += f;
            faults += f;
        }

        const double Mb = 1024 * 1024;
        var list = groups.Select(kv => new ProcessUsage(
                kv.Key,
                kv.Value.Instances,
                Math.Round(kv.Value.Cpu / (seconds * 1e7 * _cpus) * 100, 1),
                kv.Value.Gpu is { } gpu ? Math.Round(Math.Min(100, gpu), 1) : null,
                Math.Round(kv.Value.Read / Mb / seconds, 2),
                Math.Round(kv.Value.Write / Mb / seconds, 2),
                Math.Round(kv.Value.Faults / seconds, 1),
                Math.Round(kv.Value.Private / Mb),
                Math.Round(kv.Value.WorkingSet / Mb)))
            .OrderByDescending(p => p.CpuPercent).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new ProcessActivitySnapshot(now, Math.Round(seconds, 3), _cpus, list, Math.Round(faults / seconds, 1));
    }

    private sealed class Acc
    {
        public int Instances;
        public long Cpu, Read, Write, Private, WorkingSet;
        public double Faults;
        public double? Gpu;
    }
}
