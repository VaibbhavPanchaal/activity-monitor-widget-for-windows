namespace LiquidActivityMonitor.Core.Models;

/// <summary>
/// Thread-safe fixed-capacity FIFO ring buffer for sparkline history.
/// </summary>
public sealed class RingBuffer<T>
{
    private readonly T[] _buffer;
    private readonly object _gate = new();
    private int _head;
    private int _count;

    public int Capacity { get; }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    public RingBuffer(int capacity = 32)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        Capacity = capacity;
        _buffer = new T[capacity];
    }

    public RingBuffer(int capacity, T initialFillValue)
        : this(capacity)
    {
        Array.Fill(_buffer, initialFillValue);
        _head = 0;
        _count = capacity;
    }

    public void Push(T item)
    {
        lock (_gate)
        {
            if (_count < Capacity)
            {
                int tail = (_head + _count) % Capacity;
                _buffer[tail] = item;
                _count++;
            }
            else
            {
                _buffer[_head] = item;
                _head = (_head + 1) % Capacity;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Array.Clear(_buffer);
            _head = 0;
            _count = 0;
        }
    }

    public void Reset(T fillValue)
    {
        lock (_gate)
        {
            Array.Fill(_buffer, fillValue);
            _head = 0;
            _count = Capacity;
        }
    }

    public IReadOnlyList<T> Snapshot()
    {
        lock (_gate)
        {
            if (_count == 0)
            {
                return Array.Empty<T>();
            }

            T[] copy = new T[_count];
            for (int i = 0; i < _count; i++)
            {
                copy[i] = _buffer[(_head + i) % Capacity];
            }

            return Array.AsReadOnly(copy);
        }
    }
}
