using System.Runtime.InteropServices;

namespace FiftyCal.Core.Processes;

/// <summary>
/// GPU use per process from the Windows counter "\GPU Engine(*)\Utilization Percentage" (the same data Task Manager shows).
/// Instance names look like "pid_1234_luid_0x00000000_0x0000D1F2_phys_0_eng_3_engtype_3D".
/// A process's GPU % = its busiest engine type (3D, Copy, VideoDecode...), summed over that type's engines and adapters.
/// Never throws: on any problem <see cref="Read"/> returns null and the reader switches itself off.
/// </summary>
public sealed class GpuEngineUsage : IDisposable
{
    private readonly PdhCounterArray _counter = new(@"\GPU Engine(*)\Utilization Percentage");

    public static Dictionary<int, double> Aggregate(IEnumerable<(string Instance, double Value)> items)
    {
        var perType = new Dictionary<(int Pid, string Type), double>();
        foreach (var (instance, value) in items)
        {
            if (!double.IsFinite(value) || value <= 0) continue;
            if (Parse(instance) is not { } k) continue;
            perType[k] = perType.GetValueOrDefault(k) + value;
        }
        var result = new Dictionary<int, double>();
        foreach (var ((pid, _), v) in perType)
            result[pid] = Math.Max(result.GetValueOrDefault(pid), Math.Min(100, v));
        return result;
    }

    internal static (int Pid, string Type)? Parse(string instance)
    {
        if (!instance.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) return null;
        var end = instance.IndexOf('_', 4);
        if (end < 0 || !int.TryParse(instance.AsSpan(4, end - 4), out var pid)) return null;
        var t = instance.LastIndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
        return (pid, t >= 0 ? instance[(t + 8)..] : "");
    }

    /// <summary>GPU % per pid, or null (not Windows, counter missing, first call).</summary>
    public Dictionary<int, double>? Read() => _counter.Read() is { } items ? Aggregate(items) : null;

    public void Dispose() => _counter.Dispose();
}

/// <summary>
/// One PDH wildcard counter ("\Processor(*)\% DPC Time"): instance name → value per collection. Rate counters give
/// values from the second call on. Never throws: on any problem <see cref="Read"/> returns null and the reader switches itself off.
/// </summary>
public sealed class PdhCounterArray(string counterPath) : IDisposable
{
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhMoreData = 0x800007D2;

    private IntPtr _query, _counter;
    private bool _failed, _primed;

    public List<(string Instance, double Value)>? Read()
    {
        if (_failed || !OperatingSystem.IsWindows()) return null;
        try
        {
            if (_query == IntPtr.Zero && !Open()) return null;
            if (PdhCollectQueryData(_query) != 0) return null;
            if (!_primed) { _primed = true; return null; }
            uint size = 0;
            var status = PdhGetFormattedCounterArrayW(_counter, PdhFmtDouble, ref size, out _, IntPtr.Zero);
            if (status != PdhMoreData || size == 0) return status == 0 ? [] : null;
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(_counter, PdhFmtDouble, ref size, out var count, buffer) != 0) return null;
                var items = new List<(string, double)>((int)count);
                var itemSize = IntPtr.Size + 16; // szName + PDH_FMT_COUNTERVALUE (CStatus, padding, double)
                for (var i = 0; i < count; i++)
                {
                    var at = buffer + i * itemSize;
                    var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(at)) ?? "";
                    var cstatus = (uint)Marshal.ReadInt32(at + IntPtr.Size);
                    if (cstatus > 1) continue; // PDH_CSTATUS_VALID_DATA / NEW_DATA only
                    items.Add((name, BitConverter.Int64BitsToDouble(Marshal.ReadInt64(at + IntPtr.Size + 8))));
                }
                return items;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _failed = true;
            return null;
        }
    }

    private bool Open()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0 || PdhAddEnglishCounterW(_query, counterPath, IntPtr.Zero, out _counter) != 0)
        {
            Close();
            _failed = true;
            return false;
        }
        return true;
    }

    private void Close()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }

    public void Dispose()
    {
        try { Close(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}

