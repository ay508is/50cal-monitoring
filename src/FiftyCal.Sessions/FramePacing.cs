using FiftyCal.Core.Abstractions;

namespace FiftyCal.Sessions;

/// <summary>
/// Where each frame's time went and how it reached the screen, over the whole session (PresentMon detail columns).
/// Null in reports written before 0.5, or when PresentMon gave no detail columns.
/// </summary>
public sealed record FramePacing
{
    /// <summary>Frames with detail data.</summary>
    public long Frames { get; init; }
    /// <summary>Refresh rate of the primary display at the session start (from the inventory).</summary>
    public int? RefreshHz { get; init; }
    /// <summary>Most common PresentMon present mode, e.g. "Hardware: Independent Flip", "Composed: Flip".</summary>
    public string? PresentMode { get; init; }
    /// <summary>Share of frames presented with V-Sync (sync interval ≥ 1).</summary>
    public double? VSyncShare { get; init; }
    /// <summary>Share of frames that allowed tearing.</summary>
    public double? TearingShare { get; init; }
    /// <summary>Average CPU time per frame (game threads up to Present).</summary>
    public double? AvgCpuBusyMs { get; init; }
    /// <summary>Average GPU busy time per frame.</summary>
    public double? AvgGpuBusyMs { get; init; }
    /// <summary>Share of frames where the GPU was busy almost the whole frame: the video card sets the FPS.</summary>
    public double? GpuLimitedShare { get; init; }
    /// <summary>Share of frames where the CPU was busy almost the whole frame: the processor sets the FPS.</summary>
    public double? CpuLimitedShare { get; init; }
    /// <summary>Share of frames where neither was: FPS cap, V-Sync or waiting on something else.</summary>
    public double? OtherLimitedShare { get; init; }
    /// <summary>Average time from the frame's CPU start to the screen.</summary>
    public double? AvgLatencyMs { get; init; }
    /// <summary>95th percentile of that latency (rounded to 1 ms bins).</summary>
    public double? P95LatencyMs { get; init; }
    /// <summary>Share of frames whose on-screen timing is off the animation timing by more than 2 ms (uneven motion even at good FPS).</summary>
    public double? PacingErrorShare { get; init; }
    /// <summary>Share of frames faster than the refresh rate (those frames are never fully shown without tearing).</summary>
    public double? AboveRefreshShare { get; init; }
}

/// <summary>Collects <see cref="FrameDetail"/> in constant memory. Not thread-safe.</summary>
public sealed class FramePacingAccumulator
{
    public const double BoundShare = 0.85;
    public const double PacingErrorMs = 2;
    private const int LatencyBins = 500; // 1 ms bins

    private long _frames, _cpuN, _gpuN, _busyN, _cpuBound, _gpuBound, _latN, _animN, _animBad, _tearN, _tear, _syncN, _vsync;
    private double _cpuSum, _gpuSum, _latSum;
    private readonly int[] _lat = new int[LatencyBins];
    private readonly Dictionary<string, long> _modes = new(StringComparer.Ordinal);
    private readonly List<double> _frameTimes = [];
    private const int FrameSample = 50_000;

    public long Frames => _frames;

    public void Add(in FrameDetail f)
    {
        if (!(f.FrameTimeMs > 0) || double.IsInfinity(f.FrameTimeMs)) return;
        _frames++;
        if (_frameTimes.Count < FrameSample) _frameTimes.Add(f.FrameTimeMs);
        else _frameTimes[(int)(_frames % FrameSample)] = f.FrameTimeMs;

        var cpu = Ok(f.CpuBusyMs);
        var gpu = Ok(f.GpuBusyMs);
        if (cpu) { _cpuN++; _cpuSum += f.CpuBusyMs; }
        if (gpu) { _gpuN++; _gpuSum += f.GpuBusyMs; }
        if (cpu && gpu)
        {
            _busyN++;
            var c = f.CpuBusyMs / f.FrameTimeMs;
            var g = f.GpuBusyMs / f.FrameTimeMs;
            if (g >= BoundShare && g >= c) _gpuBound++;
            else if (c >= BoundShare) _cpuBound++;
        }
        if (Ok(f.DisplayLatencyMs))
        {
            _latN++;
            _latSum += f.DisplayLatencyMs;
            _lat[Math.Min(LatencyBins - 1, (int)f.DisplayLatencyMs)]++;
        }
        if (!double.IsNaN(f.AnimationErrorMs) && !double.IsInfinity(f.AnimationErrorMs))
        {
            _animN++;
            if (Math.Abs(f.AnimationErrorMs) > PacingErrorMs) _animBad++;
        }
        if (f.AllowsTearing is { } t) { _tearN++; if (t) _tear++; }
        if (f.SyncInterval is { } s) { _syncN++; if (s >= 1) _vsync++; }
        if (!string.IsNullOrEmpty(f.PresentMode) && (_modes.Count < 16 || _modes.ContainsKey(f.PresentMode)))
            _modes[f.PresentMode] = _modes.GetValueOrDefault(f.PresentMode) + 1;
    }

    public void Merge(FramePacingAccumulator o)
    {
        if (o._frames == 0) return;
        _frames += o._frames; _cpuN += o._cpuN; _gpuN += o._gpuN; _busyN += o._busyN; _cpuBound += o._cpuBound; _gpuBound += o._gpuBound;
        _latN += o._latN; _animN += o._animN; _animBad += o._animBad; _tearN += o._tearN; _tear += o._tear; _syncN += o._syncN; _vsync += o._vsync;
        _cpuSum += o._cpuSum; _gpuSum += o._gpuSum; _latSum += o._latSum;
        for (var i = 0; i < LatencyBins; i++) _lat[i] += o._lat[i];
        foreach (var (k, v) in o._modes) _modes[k] = _modes.GetValueOrDefault(k) + v;
        foreach (var x in o._frameTimes) if (_frameTimes.Count < FrameSample) _frameTimes.Add(x);
    }

    public void Clear()
    {
        _frames = _cpuN = _gpuN = _busyN = _cpuBound = _gpuBound = _latN = _animN = _animBad = _tearN = _tear = _syncN = _vsync = 0;
        _cpuSum = _gpuSum = _latSum = 0;
        Array.Clear(_lat);
        _modes.Clear();
        _frameTimes.Clear();
    }

    /// <summary>Null when fewer than 100 frames carried any detail.</summary>
    public FramePacing? Build(int? refreshHz)
    {
        if (_frames < 100 || (_cpuN == 0 && _gpuN == 0 && _latN == 0 && _animN == 0 && _syncN == 0 && _modes.Count == 0)) return null;
        double? Share(long part, long of) => of < 100 ? null : Math.Round((double)part / of, 3);
        double? P95()
        {
            if (_latN < 100) return null;
            long need = (long)Math.Ceiling(_latN * 0.95), seen = 0;
            for (var i = 0; i < LatencyBins; i++) { seen += _lat[i]; if (seen >= need) return i + 1; }
            return LatencyBins;
        }
        double? above = null;
        if (refreshHz is > 0 && _frameTimes.Count >= 100)
        {
            var refreshMs = 1000.0 / refreshHz.Value;
            above = Math.Round(_frameTimes.Count(x => x < refreshMs * 0.97) / (double)_frameTimes.Count, 3);
        }
        return new FramePacing
        {
            Frames = _frames,
            RefreshHz = refreshHz,
            PresentMode = _modes.Count == 0 ? null : _modes.MaxBy(kv => kv.Value).Key,
            VSyncShare = Share(_vsync, _syncN),
            TearingShare = Share(_tear, _tearN),
            AvgCpuBusyMs = _cpuN < 100 ? null : Math.Round(_cpuSum / _cpuN, 2),
            AvgGpuBusyMs = _gpuN < 100 ? null : Math.Round(_gpuSum / _gpuN, 2),
            GpuLimitedShare = Share(_gpuBound, _busyN),
            CpuLimitedShare = Share(_cpuBound, _busyN),
            OtherLimitedShare = Share(_busyN - _gpuBound - _cpuBound, _busyN),
            AvgLatencyMs = _latN < 100 ? null : Math.Round(_latSum / _latN, 1),
            P95LatencyMs = P95(),
            PacingErrorShare = Share(_animBad, _animN),
            AboveRefreshShare = above,
        };
    }

    private static bool Ok(double v) => v >= 0 && !double.IsInfinity(v);
}
