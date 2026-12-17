using System.Globalization;

namespace FiftyCal.Fps.PresentMon;

/// <summary>One presented frame as reported by PresentMon.</summary>
/// <param name="TimeMs">When the frame started on the CPU, in ms. With --qpc_time_ms this is QueryPerformanceCounter time (= Stopwatch time).</param>
/// <param name="FrameTimeMs">Time since the previous Present() of the same swap chain (MsBetweenPresents). 0 for an extra
/// displayed instance of the same present (a generated frame: DLSS 4 multi frame generation / flip metering).</param>
/// <param name="DisplayMs">Time since the previous frame reached the screen (MsBetweenDisplayChange), NaN if unknown or dropped.
/// Counts generated frames too, so "displayed FPS" is what the player sees, while presents give the game's native FPS.</param>
public readonly record struct FrameRecord(
    string Application,
    int ProcessId,
    string? SwapChain,
    string? Runtime,
    string? PresentMode,
    double TimeMs,
    double FrameTimeMs,
    double DisplayMs = double.NaN,
    double CpuBusyMs = double.NaN,
    double GpuBusyMs = double.NaN,
    double DisplayLatencyMs = double.NaN,
    double AnimationErrorMs = double.NaN,
    bool? AllowsTearing = null,
    int? SyncInterval = null);

/// <summary>
/// Parses PresentMon CSV output line by line. Columns are looked up by header name, so the parser works with
/// PresentMon 1.x, 2.x default and --v2_metrics layouts. Lines before the header (warnings) are ignored;
/// a new header line (PresentMon restarted) replaces the column map.
/// </summary>
public sealed class PresentMonCsvParser
{
    // Frame time: presented FPS first (what RTSS/Afterburner show; includes frame generation), then the 2.x names.
    private static readonly string[] FrameTimeColumns = ["MsBetweenPresents", "FrameTime", "MsBetweenAppStart"];

    // Time columns and their unit (ms per unit).
    private static readonly (string Name, double MsPerUnit, bool Qpc)[] TimeColumns =
    [
        ("CPUStartQPCTimeInMs", 1, true), ("CPUStartQPCTime", 1, true),
        ("CPUStartTimeInMs", 1, false), ("TimeInMs", 1, false),
        ("CPUStartTimeInSeconds", 1000, false), ("TimeInSeconds", 1000, false), ("CPUStartTime", 1000, false),
    ];

    // Display change: PresentMon 1.x/2.x default CSV, then the --v2_metrics name.
    private static readonly string[] DisplayColumns = ["MsBetweenDisplayChange", "DisplayedTime"];

    private int _app = -1, _pid = -1, _swap = -1, _runtime = -1, _mode = -1, _time = -1, _frame = -1, _display = -1, _columns;
    private int _cpuBusy = -1, _cpuWait = -1, _gpuBusy = -1, _latency = -1, _untilDisplayed = -1, _animError = -1, _tearing = -1, _sync = -1;
    private double _msPerUnit = 1;

    /// <summary>True once a usable header has been seen.</summary>
    public bool HasHeader => _app >= 0 && _pid >= 0 && _frame >= 0;

    /// <summary>True if the time column is QPC-based, i.e. comparable with <see cref="System.Diagnostics.Stopwatch"/> time.</summary>
    public bool TimeIsQpc { get; private set; }

    /// <summary>Lines that looked like data but could not be parsed (for diagnostics).</summary>
    public long BadLines { get; private set; }

    /// <summary>Parses one line. Returns false for the header, blank lines, warnings and malformed rows.</summary>
    public bool TryParse(string? line, out FrameRecord frame)
    {
        frame = default;
        if (string.IsNullOrWhiteSpace(line)) return false;
        if (line.StartsWith("Application,", StringComparison.Ordinal))
        {
            ReadHeader(line);
            return false;
        }
        if (!HasHeader) return false;

        var f = line.Split(',');
        // A process name can in theory contain a comma; PresentMon does not quote it. Extra fields shift everything, so skip.
        if (f.Length != _columns) { BadLines++; return false; }

        var displayMs = _display >= 0 && TryNumber(f[_display], out var d) && d > 0 ? d : double.NaN;
        if (!TryNumber(f[_frame], out var frameMs)) frameMs = double.NaN;
        // A row is useful if it is a present (frame time > 0) or a displayed frame (generated frames have only that).
        if (!int.TryParse(f[_pid], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) || !(frameMs > 0 || displayMs > 0))
        {
            BadLines++;
            return false;
        }
        var time = _time >= 0 && TryNumber(f[_time], out var t) ? t * _msPerUnit : double.NaN;

        frame = new FrameRecord(
            f[_app],
            pid,
            _swap >= 0 ? f[_swap] : null,
            _runtime >= 0 ? f[_runtime] : null,
            _mode >= 0 ? NullIfNa(f[_mode]) : null,
            time,
            frameMs > 0 ? frameMs : 0,
            displayMs,
            Num(f, _cpuBusy),
            Num(f, _gpuBusy),
            Latency(f),
            Num(f, _animError),
            _tearing >= 0 && int.TryParse(f[_tearing], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tear) ? tear != 0 : null,
            _sync >= 0 && int.TryParse(f[_sync], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sync) ? sync : null);
        return true;
    }

    private void ReadHeader(string line)
    {
        var h = line.Split(',');
        _columns = h.Length;
        int Find(string name) => Array.FindIndex(h, c => c.Equals(name, StringComparison.OrdinalIgnoreCase));

        _app = Find("Application");
        _pid = Find("ProcessID");
        _swap = Find("SwapChainAddress");
        _runtime = Find("PresentRuntime");
        _mode = Find("PresentMode");
        _frame = FrameTimeColumns.Select(Find).FirstOrDefault(i => i >= 0, -1);
        _display = DisplayColumns.Select(Find).FirstOrDefault(i => i >= 0, -1);
        // PresentMon 2.x default CSV: MsCPUBusy, MsCPUWait, MsGPUBusy (with GPU tracking), MsUntilDisplayed, MsAnimationError;
        // --v2_metrics: CPUBusy, GPUBusy, DisplayLatency, AnimationError; 1.x: msGPUActive.
        int Any(params string[] names) => names.Select(Find).FirstOrDefault(i => i >= 0, -1);
        _cpuBusy = Any("MsCPUBusy", "CPUBusy");
        _cpuWait = Any("MsCPUWait", "CPUWait");
        _gpuBusy = Any("MsGPUBusy", "GPUBusy", "MsGPUActive");
        _latency = Any("MsDisplayLatency", "DisplayLatency");
        _untilDisplayed = Find("MsUntilDisplayed");
        _animError = Any("MsAnimationError", "AnimationError");
        _tearing = Find("AllowsTearing");
        _sync = Find("SyncInterval");
        _time = -1;
        TimeIsQpc = false;
        foreach (var (name, ms, qpc) in TimeColumns)
        {
            var i = Find(name);
            if (i < 0) continue;
            _time = i;
            _msPerUnit = ms;
            TimeIsQpc = qpc;
            break;
        }
    }

    /// <summary>CPU start of the frame → on screen. Direct column, or CPU busy + CPU wait + Present → displayed.</summary>
    private double Latency(string[] f)
    {
        if (_latency >= 0) return Num(f, _latency);
        var busy = Num(f, _cpuBusy);
        var wait = Num(f, _cpuWait);
        var until = Num(f, _untilDisplayed);
        return double.IsNaN(busy) || double.IsNaN(until) ? double.NaN : busy + (double.IsNaN(wait) ? 0 : wait) + until;
    }

    private static double Num(string[] f, int i) => i >= 0 && TryNumber(f[i], out var v) ? v : double.NaN;

    private static bool TryNumber(string s, out double v) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);

    private static string? NullIfNa(string s) => s.Length == 0 || s == "NA" || s == "Other" ? null : s;
}
