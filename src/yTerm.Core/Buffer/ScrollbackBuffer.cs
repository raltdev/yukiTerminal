namespace YTerm.Core.Buffer;

/// <summary>
/// Fixed-capacity ring buffer storing lines scrolled off the top of the primary terminal screen.
/// </summary>
public sealed class ScrollbackBuffer
{
    private TerminalLine[] _ring;
    private int _start;
    private int _count;

    public int Capacity => _ring.Length;
    public int Count => _count;

    public ScrollbackBuffer(int capacity)
    {
        _ring = capacity > 0 ? new TerminalLine[capacity] : [];
    }

    public void Push(TerminalLine line)
    {
        if (_ring.Length == 0)
        {
            return;
        }

        if (_count < _ring.Length)
        {
            int index = (_start + _count) % _ring.Length;
            _ring[index] = line;
            _count++;
        }
        else
        {
            _ring[_start] = line;
            _start = (_start + 1) % _ring.Length;
        }
    }

    /// <summary>
    /// Gets a scrollback line by chronological index (0 = oldest, Count - 1 = most recent).
    /// </summary>
    public TerminalLine this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            return _ring[(_start + index) % _ring.Length];
        }
    }

    public void Clear()
    {
        Array.Clear(_ring);
        _start = 0;
        _count = 0;
    }

    public void SetCapacity(int newCapacity)
    {
        newCapacity = Math.Max(0, newCapacity);
        if (newCapacity == _ring.Length)
        {
            return;
        }

        var next = newCapacity > 0 ? new TerminalLine[newCapacity] : [];
        int keep = Math.Min(_count, newCapacity);
        int skip = _count - keep;

        for (int i = 0; i < keep; i++)
        {
            next[i] = this[skip + i];
        }

        _ring = next;
        _start = 0;
        _count = keep;
    }
}
