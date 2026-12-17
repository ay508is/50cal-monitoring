using System.Runtime.InteropServices;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Models;

namespace FiftyCal.Core.Processes;

/// <summary>
/// Samples every process once a second on its own thread (one NtQuerySystemInformation call + the GPU Engine counters,
/// a few milliseconds), so the agent's sensor loop never waits for it. Adds the system-wide hard page fault rate to every
/// sample ("/system/memory/hard-faults"): reads from the page file or mapped files that the game had to wait for.
/// Starts on the first <see cref="Contribute"/>. Windows only; elsewhere <see cref="Latest"/> stays null.
/// </summary>
public sealed class ProcessActivityMonitor : IProcessActivitySource, IReadingContributor, IDisposable
{
    public const string HardFaultsId = "/system/memory/hard-faults";
    public const string DriverTimeId = "/system/drivers/dpc-isr-max-core";
    private const int SystemProcessInformation = 5;
    private const uint StatusInfoLengthMismatch = 0xC0000004;

    private readonly TimeSpan _interval;
    private readonly ProcessActivityTracker _tracker = new(Environment.ProcessorCount);
    private readonly GpuEngineUsage _gpu = new();
    // Processor Information would split by group, but Processor covers up to 64 CPUs per group and is cheaper.
    private readonly PdhCounterArray _dpc = new(@"\Processor(*)\% DPC Time");
    private readonly PdhCounterArray _isr = new(@"\Processor(*)\% Interrupt Time");
    private readonly object _lock = new();
    private Timer? _timer;
    private volatile ProcessActivitySnapshot? _latest;
    private int _bufferSize = 512 * 1024;
    private bool _failed, _disposed;

    public ProcessActivityMonitor(TimeSpan? interval = null) => _interval = interval ?? TimeSpan.FromSeconds(1);

    public ProcessActivitySnapshot? Latest => _latest is { } s && DateTimeOffset.UtcNow - s.Time < TimeSpan.FromSeconds(5) ? s : null;

    /// <summary>Set if sampling failed for good (reason for the log / data gaps).</summary>
    public string? Error { get; private set; }

    public void Start()
    {
        lock (_lock)
        {
            if (_timer is not null || _disposed || !OperatingSystem.IsWindows()) return;
            _timer = new Timer(_ => Tick(), null, TimeSpan.Zero, _interval);
        }
    }

    public void Contribute(DateTimeOffset now, List<SensorReading> readings)
    {
        Start();
        if (Latest is { } s)
        {
            readings.Add(new SensorReading("System", "Windows", "Memory", "Hard page faults", HardFaultsId, (float)s.HardFaultsPerSec, "/s"));
            if (s.DriverTimeMaxCorePercent is { } d)
                readings.Add(new SensorReading("System", "Windows", "Load", "DPC + interrupts, busiest CPU", DriverTimeId, (float)d, "%"));
        }
    }

    private void Tick()
    {
        if (_failed || !Monitor.TryEnter(_lock)) return; // previous tick still running: skip
        try
        {
            if (_disposed) return;
            var raw = Query();
            if (raw is null) return;
            var gpu = _gpu.Read();
            var (maxCore, total) = ProcessActivitySnapshot.DriverTime(_dpc.Read(), _isr.Read());
            if (_tracker.Update(DateTimeOffset.UtcNow, raw, gpu) is { } s)
                _latest = s with { DriverTimeMaxCorePercent = maxCore, DriverTimeTotalPercent = total };
        }
        catch (Exception e)
        {
            // Never let a timer thread take the service down.
            Error = e.Message;
            _failed = true;
        }
        finally { Monitor.Exit(_lock); }
    }

    private List<RawProcess>? Query()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(_bufferSize);
            try
            {
                var status = NtQuerySystemInformation(SystemProcessInformation, buffer, _bufferSize, out var needed);
                if (status == StatusInfoLengthMismatch)
                {
                    _bufferSize = Math.Max(_bufferSize * 2, needed + 64 * 1024);
                    continue;
                }
                if (status != 0)
                {
                    Error = $"NtQuerySystemInformation 0x{status:X8}";
                    _failed = true;
                    return null;
                }
                var length = needed > 0 ? Math.Min(needed, _bufferSize) : _bufferSize;
                var bytes = new byte[length];
                Marshal.Copy(buffer, bytes, 0, length);
                return SystemProcessInfo.Parse(bytes, buffer.ToInt64());
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            _gpu.Dispose();
            _dpc.Dispose();
            _isr.Dispose();
        }
    }

    [DllImport("ntdll.dll")]
    private static extern uint NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returnLength);
}
