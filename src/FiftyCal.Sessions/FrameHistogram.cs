namespace FiftyCal.Sessions;

/// <summary>
/// Frame times of a whole session in constant memory: 0.1 ms bins up to 250 ms, longer frames kept exactly.
/// Percentiles are accurate to 0.1 ms, which at 60–300 FPS is well under 1 FPS of error. Not thread-safe.
/// </summary>
public sealed class FrameHistogram
{
    public const double BinMs = 0.1;
    public const double RangeMs = 250;
    private const int MaxLong = 20_000;

    private readonly int[] _bins = new int[(int)(RangeMs / BinMs)];
    private readonly List<double> _long = [];

    public long Count { get; private set; }
    public double SumMs { get; private set; }
    public double MaxMs { get; private set; }

    public void Add(double frameMs)
    {
        if (!(frameMs > 0) || double.IsInfinity(frameMs)) return;
        Count++;
        SumMs += frameMs;
        if (frameMs > MaxMs) MaxMs = frameMs;
        var bin = (int)(frameMs / BinMs);
        if (bin < _bins.Length) _bins[bin]++;
        else if (_long.Count < MaxLong) _long.Add(frameMs);
        else _bins[^1]++; // absurdly many hitches: clamp rather than grow
    }

    /// <summary>Adds all frames of <paramref name="other"/>.</summary>
    public void Merge(FrameHistogram other)
    {
        if (other.Count == 0) return;
        Count += other.Count;
        SumMs += other.SumMs;
        MaxMs = Math.Max(MaxMs, other.MaxMs);
        for (var i = 0; i < _bins.Length; i++) _bins[i] += other._bins[i];
        foreach (var x in other._long) if (_long.Count < MaxLong) _long.Add(x); else _bins[^1]++;
    }

    public void Clear()
    {
        Array.Clear(_bins);
        _long.Clear();
        Count = 0;
        SumMs = MaxMs = 0;
    }

    public double? AvgFps => Count > 0 && SumMs > 0 ? Count * 1000.0 / SumMs : null;

    /// <summary>Nearest-rank percentile (same method as the overlay's FrameMath), bin centre.</summary>
    public double? Percentile(double p)
    {
        if (Count == 0) return null;
        var rank = Math.Clamp((long)Math.Ceiling(p * Count), 1, Count);
        long seen = 0;
        for (var i = 0; i < _bins.Length; i++)
        {
            seen += _bins[i];
            if (seen >= rank) return (i + 0.5) * BinMs;
        }
        _long.Sort();
        var idx = (int)Math.Clamp(rank - seen - 1, 0, _long.Count - 1);
        return _long.Count > 0 ? _long[idx] : MaxMs;
    }

    /// <summary>Frames strictly longer than <paramref name="ms"/> (bin resolution).</summary>
    public long CountAbove(double ms)
    {
        long n = 0;
        var from = (int)Math.Floor(ms / BinMs) + 1;
        for (var i = Math.Max(0, from); i < _bins.Length; i++) n += _bins[i];
        foreach (var x in _long) if (x > ms) n++;
        return n;
    }
}
