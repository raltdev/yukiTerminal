namespace YTerm.Core.Buffer;

/// <summary>
/// A single row of cells in the terminal grid or scrollback buffer.
/// </summary>
public sealed class TerminalLine
{
    private Cell[] _cells;

    public int Length => _cells.Length;
    public bool IsWrapped { get; set; }
    public bool IsDirty { get; set; } = true;

    public TerminalLine(int columns, Cell? fill = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        _cells = new Cell[columns];
        Array.Fill(_cells, fill ?? Cell.Empty);
    }

    public ref Cell this[int column] => ref _cells[column];

    public ReadOnlySpan<Cell> Cells => _cells;

    public void Clear(Cell fill)
    {
        Array.Fill(_cells, fill);
        IsWrapped = false;
        IsDirty = true;
    }

    public void ClearRange(int startCol, int endColExclusive, Cell fill)
    {
        int start = Math.Clamp(startCol, 0, _cells.Length);
        int end = Math.Clamp(endColExclusive, start, _cells.Length);
        for (int i = start; i < end; i++)
        {
            _cells[i] = fill;
        }
        IsDirty = true;
    }

    public void Resize(int newColumns, Cell fill)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(newColumns, 1);
        if (newColumns == _cells.Length)
        {
            return;
        }

        var next = new Cell[newColumns];
        int copyCount = Math.Min(_cells.Length, newColumns);
        Array.Copy(_cells, next, copyCount);
        for (int i = copyCount; i < newColumns; i++)
        {
            next[i] = fill;
        }

        _cells = next;
        IsDirty = true;
    }

    public TerminalLine Clone()
    {
        var copy = new TerminalLine(_cells.Length);
        Array.Copy(_cells, copy._cells, _cells.Length);
        copy.IsWrapped = IsWrapped;
        copy.IsDirty = true;
        return copy;
    }

    public string GetText(bool trimTrailingSpaces = true)
    {
        int end = _cells.Length;
        if (trimTrailingSpaces)
        {
            while (end > 0 && (_cells[end - 1].Character == ' ' || _cells[end - 1].Character == '\0'))
            {
                end--;
            }
        }

        if (end == 0)
        {
            return string.Empty;
        }

        return string.Create(end, _cells, static (span, cells) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                char ch = cells[i].Character;
                span[i] = ch == '\0' ? ' ' : ch;
            }
        });
    }
}
