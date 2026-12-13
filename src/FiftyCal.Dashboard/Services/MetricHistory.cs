namespace FiftyCal.Dashboard.Services;

/// <summary>
/// Кольцевой буфер значений одного показателя за последний час (1 точка в секунду).
/// Пишется и читается только из UI-потока.
/// </summary>
public sealed class MetricHistory(int capacity = MetricHistory.DefaultCapacity)
{
    public const int DefaultCapacity = 3600;

    private readonly DateTimeOffset[] _t = new DateTimeOffset[capacity];
    private readonly float[] _v = new float[capacity];
    private int _start;

    public int Count { get; private set; }

    /// <summary>Последнее значение (NaN = пропуск в данных).</summary>
    public float? Last => Count > 0 && !float.IsNaN(_v[Index(Count - 1)]) ? _v[Index(Count - 1)] : null;

    public DateTimeOffset? LastTime => Count > 0 ? _t[Index(Count - 1)] : null;

    public void Add(DateTimeOffset time, float? value)
    {
        var v = value is { } x && float.IsFinite(x) ? x : float.NaN;
        if (Count < _t.Length)
        {
            _t[Index(Count)] = time;
            _v[Index(Count)] = v;
            Count++;
        }
        else
        {
            _t[_start] = time;
            _v[_start] = v;
            _start = (_start + 1) % _t.Length;
        }
    }

    public (DateTimeOffset Time, float Value) this[int i] => (_t[Index(i)], _v[Index(i)]);

    /// <summary>Индекс первой точки не раньше <paramref name="from"/> (бинарный поиск: время растёт монотонно).</summary>
    public int FirstIndexAtOrAfter(DateTimeOffset from)
    {
        int lo = 0, hi = Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (_t[Index(mid)] < from) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>Максимум за окно (без пропусков), null если данных нет.</summary>
    public float? Max(DateTimeOffset from)
    {
        float? max = null;
        for (var i = FirstIndexAtOrAfter(from); i < Count; i++)
        {
            var v = _v[Index(i)];
            if (!float.IsNaN(v) && (max is null || v > max)) max = v;
        }
        return max;
    }

    public void Clear()
    {
        _start = 0;
        Count = 0;
    }

    private int Index(int i) => (_start + i) % _t.Length;
}
