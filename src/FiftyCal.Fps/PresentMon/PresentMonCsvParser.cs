using System.Globalization;

namespace FiftyCal.Fps.PresentMon;

/// <summary>One presented frame as reported by PresentMon.</summary>
/// <param name="TimeMs">When the frame started on the CPU, in ms. With --qpc_time_ms this is QueryPerformanceCounter time (= Stopwatch time).</param>
/// <param name="FrameTimeMs">Time since the previous Present() of the same swap chain (MsBetweenPresents).</param>
public readonly record struct FrameRecord(
    string Application,
    int ProcessId,
    string? SwapChain,
    string? Runtime,
    string? PresentMode,
    double TimeMs,
    double FrameTimeMs);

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

    private int _app = -1, _pid = -1, _swap = -1, _runtime = -1, _mode = -1, _time = -1, _frame = -1, _columns;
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

        if (!int.TryParse(f[_pid], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid)
            || !TryNumber(f[_frame], out var frameMs) || frameMs <= 0)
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
            frameMs);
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

    private static bool TryNumber(string s, out double v) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);

    private static string? NullIfNa(string s) => s.Length == 0 || s == "NA" || s == "Other" ? null : s;
}
