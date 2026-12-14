namespace FiftyCal.BlackBox.Buffer;

/// <summary>Fixed-size, thread-safe ring buffer. Oldest items are overwritten.</summary>
public sealed class RingBuffer<T>
{
    private readonly T[] _items;
    private readonly object _lock = new();
    private int _next;
    private int _count;

    public RingBuffer(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _items = new T[capacity];
    }

    public int Capacity => _items.Length;

    public int Count { get { lock (_lock) return _count; } }

    public void Add(T item)
    {
        lock (_lock)
        {
            _items[_next] = item;
            _next = (_next + 1) % _items.Length;
            if (_count < _items.Length) _count++;
        }
    }

    /// <summary>Copy of the contents, oldest first.</summary>
    public T[] Snapshot()
    {
        lock (_lock)
        {
            var result = new T[_count];
            var start = (_next - _count + _items.Length) % _items.Length;
            for (var i = 0; i < _count; i++)
                result[i] = _items[(start + i) % _items.Length];
            return result;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            Array.Clear(_items);
            _next = 0;
            _count = 0;
        }
    }
}
