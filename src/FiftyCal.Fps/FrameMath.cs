namespace FiftyCal.Fps;

/// <summary>Frame statistics over a window of frame times (ms). Lows/percentiles are null when there are too few frames to mean anything.</summary>
public readonly record struct WindowStats(
    int Frames,
    double Fps,
    double AvgFrameTimeMs,
    double MaxFrameTimeMs,
    double? P99FrameTimeMs,
    double? P999FrameTimeMs,
    double? MedianFrameTimeMs,
    int Stutters)
{
    /// <summary>1% low FPS = 1000 / 99th percentile frame time ("percentile" method, as CapFrameX P1 / FrameView).</summary>
    public double? Low1PercentFps => P99FrameTimeMs is > 0 and var p ? 1000 / p : null;

    /// <summary>0.1% low FPS = 1000 / 99.9th percentile frame time.</summary>
    public double? Low01PercentFps => P999FrameTimeMs is > 0 and var p ? 1000 / p : null;
}

public static class FrameMath
{
    /// <summary>Fewer frames than this in the lows window: no 1% low (it would just be the single worst frame).</summary>
    public const int MinFramesFor1PercentLow = 20;

    /// <summary>Fewer frames than this: no 0.1% low.</summary>
    public const int MinFramesFor01PercentLow = 500;

    /// <param name="recent">Frame times in the short stats window (FPS, avg, max, stutters).</param>
    /// <param name="lows">Frame times in the long lows window (percentiles, median for the stutter threshold). Usually contains <paramref name="recent"/>.</param>
    public static WindowStats Compute(IReadOnlyList<double> recent, IReadOnlyList<double> lows, double stutterFactor, double stutterMinExtraMs)
    {
        double? p99 = null, p999 = null, median = null;
        if (lows.Count > 0)
        {
            var sorted = lows.ToArray();
            Array.Sort(sorted);
            median = Percentile(sorted, 0.5);
            if (sorted.Length >= MinFramesFor1PercentLow) p99 = Percentile(sorted, 0.99);
            if (sorted.Length >= MinFramesFor01PercentLow) p999 = Percentile(sorted, 0.999);
        }

        if (recent.Count == 0)
            return new WindowStats(0, 0, 0, 0, p99, p999, median, 0);

        double sum = 0, max = 0;
        var stutters = 0;
        var threshold = median is { } m ? Math.Max(m * stutterFactor, m + stutterMinExtraMs) : double.PositiveInfinity;
        foreach (var ms in recent)
        {
            sum += ms;
            if (ms > max) max = ms;
            if (ms > threshold) stutters++;
        }
        var avg = sum / recent.Count;
        return new WindowStats(recent.Count, 1000 / avg, avg, max, p99, p999, median, stutters);
    }

    /// <summary>Nearest-rank percentile of an ascending array.</summary>
    public static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return double.NaN;
        var rank = (int)Math.Ceiling(p * sorted.Length) - 1;
        return sorted[Math.Clamp(rank, 0, sorted.Length - 1)];
    }
}
